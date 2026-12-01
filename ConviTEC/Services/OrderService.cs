using ConviTEC.Models;
using ConviTEC.Structures;

namespace ConviTEC.Services;
//Clase de metodos para gestionar el servicio de las ordenes
public static class OrderService
{ //Crea el pedido
    public static Pedido[] CrearPedido(Pedido pedido,Pedido[] historial,ExistenciaSede[] inventario,string sedeId,string rutaArchivoPedidos,Func<string, bool> destinoAlcanzable)
    {
        ArgumentNullException.ThrowIfNull(pedido); //Tira null si los parametros estan vacios
        ArgumentNullException.ThrowIfNull(historial); //igual que arriba
        ArgumentNullException.ThrowIfNull(inventario); //igual que arriba
        ArgumentNullException.ThrowIfNull(destinoAlcanzable);//igual que arriba
        if (string.IsNullOrWhiteSpace(pedido.Id)) //le asigna un id si no viene con uno
            pedido.Id = Guid.NewGuid().ToString();
        foreach (Pedido existente in historial) //busca si el pedido esta en el historial para no repetirlo
        {
            if (existente.Id == pedido.Id)
                throw new InvalidOperationException(
                    $"Ya existe el pedido {pedido.Id}.");
        }
        bool valido = !string.IsNullOrWhiteSpace(pedido.Destino) && pedido.Detalles is { Length: > 0 }; //valora si el pedido es valido
        if (valido)
        {
            foreach (DetallePedido detalle in pedido.Detalles)
            { // Si se cumple la condición para y lo pone como rechazado
                if (detalle is null || string.IsNullOrWhiteSpace(detalle.CodigoProducto) ||detalle.Cantidad <= 0 ||detalle.PrecioUnitario < 0)
                {
                    valido = false;
                    break;
                }
            }
        }
        if (valido && !destinoAlcanzable(pedido.Destino)) //Busca si el destino es alcanzable
            valido = false;
        if (valido && !HayStockLocalSuficiente(pedido.Detalles, inventario)) //Busca si hay stock
            valido = false;
        pedido.SedeOrigen = sedeId; //asigna la sede de origen
        pedido.Estado = valido ? "Pendiente" : "Rechazado"; //asigna el estado del pedido
        Pedido[] historialActualizado = Agregar(historial, pedido); //actualiza el historial
        PersistenceService.Guardar(rutaArchivoPedidos, historialActualizado); //Guarda el pedido
        return historialActualizado;
    }
    // Valida un pedido y solicita a las sedes proveedoras que aparten
    // temporalmente las cantidades que cada una puede aportar.
    public static async Task<Pedido[]> CrearPedidoDistribuidoAsync(
        Pedido pedido,
        Pedido[] historial,
        string sedeOrigen,
        GlobalStockService catalogoGlobal,
        RabbitMqService rabbit,
        string rutaArchivoPedidos,
        Func<string, string?> validarRuta)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        ArgumentNullException.ThrowIfNull(historial);
        ArgumentNullException.ThrowIfNull(catalogoGlobal);
        ArgumentNullException.ThrowIfNull(rabbit);
        ArgumentNullException.ThrowIfNull(validarRuta);
        // Si el cliente no mandó ID, se genera uno para identificar las reservas.
        if (string.IsNullOrWhiteSpace(pedido.Id))
            pedido.Id = Guid.NewGuid().ToString();
        // Evita registrar dos veces el mismo pedido.
        foreach (Pedido existente in historial)
        {
            if (existente.Id == pedido.Id)
                throw new InvalidOperationException($"Ya existe el pedido {pedido.Id}.");
        }
        pedido.SedeOrigen = sedeOrigen;
        // Antes de pedir stock se valida la forma del pedido y su destino.
        // Todo esto va ANTES de pedir reservas: si se rechaza aquí,
        // ninguna sede apartó nada y no hay nada que liberar.
        string? motivo;
        if (!PedidoDistribuidoValido(pedido))
            motivo = "El pedido necesita un destino y productos con código, cantidad mayor que 0 y precio válido.";
        else
            motivo = validarRuta(pedido.Destino);   // aquí entra tu Dijkstra

        if (motivo is not null)
        {  
            pedido.Estado = "Rechazado";
            pedido.MotivoRechazo = motivo;
            return GuardarPedido(pedido, historial, rutaArchivoPedidos);
        }
        // Usa el catálogo solo para decidir a qué sedes preguntar.
        // Cada sede proveedora todavía comprobará su inventario real.
        ReservaSedePlan[]? planes = CrearPlanesDeReserva(
            pedido.Detalles,
            catalogoGlobal.ObtenerProductos());
        if (planes is null || planes.Length == 0)
        {
            pedido.Estado = "Rechazado";
            pedido.MotivoRechazo = "Algún producto no está en el catálogo global o no hay stock global suficiente para cubrir el pedido.";
            return GuardarPedido(pedido, historial, rutaArchivoPedidos);
        }
        // Guarda cuáles sedes ya aceptaron, para poder cancelar sus reservas
        // si una solicitud posterior falla.
        ReservaSedePlan[] reservasAceptadas = Array.Empty<ReservaSedePlan>();
        // Solo se vuelve true si todas las sedes aceptan y el pedido queda guardado.
        bool pedidoAceptadoYGuardado = false;
        string motivoReserva = "Una de las sedes no pudo reservar su parte.";
        try
        {
            foreach (ReservaSedePlan plan in planes)
            {
                // La sede destino recibe solamente los productos que debe aportar.
                var solicitud = new MensajeRabbit
                {
                    Tipo = "RESERVAR_STOCK",
                    PedidoId = pedido.Id,
                    SedeOrigen = sedeOrigen,
                    SedeDestino = plan.SedeId,
                    Detalles = plan.Detalles
                };
                MensajeRabbit respuesta;
                try
                {
                    // RabbitMQ espera una respuesta concreta de esa sede.
                    respuesta = await rabbit.SolicitarRespuestaAsync(
                        solicitud,
                        TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                    // Sin respuesta dentro del límite, tratamos la reserva como fallida.
                    motivoReserva = $"La sede {plan.SedeId} no respondió a tiempo.";
                    break;
                }
                // Si la sede rechaza, no se piden reservas a las siguientes.
                if (respuesta.Tipo != "RESERVA_OK" || respuesta.Aceptada != true)
                {
                    motivoReserva = $"La sede {plan.SedeId} no pudo reservar su parte: {respuesta.MensajeRespuesta}";
                    break;
                }
                // Recordamos esta sede porque su reserva debe cancelarse
                // si otra sede no puede aportar su parte.
                reservasAceptadas = Agregar(reservasAceptadas, plan);
            }
            if (reservasAceptadas.Length == planes.Length)
            {
                // El pedido conserva qué sedes reservaron stock para confirmarlo
                // o cancelarlo posteriormente durante la entrega.
                pedido.SedesParticipantes = new string[planes.Length];
                for (int i = 0; i < planes.Length; i++)
                    pedido.SedesParticipantes[i] = planes[i].SedeId;
                pedido.Estado = "Pendiente";
                // Se guarda antes de considerar finalizada la operación.
                Pedido[] nuevoHistorial =GuardarPedido(pedido, historial, rutaArchivoPedidos);
                pedidoAceptadoYGuardado = true;
                return nuevoHistorial;
            }
            // Una o más sedes no reservaron; el pedido queda rechazado.
            pedido.MotivoRechazo = motivoReserva;
            pedido.Estado = "Rechazado";
            return GuardarPedido(pedido, historial, rutaArchivoPedidos);
        }
        finally
        {
            // Si hubo rechazo, timeout o error al guardar, libera las reservas
            // que sí habían sido aceptadas.
            if (!pedidoAceptadoYGuardado)
            {
                await CancelarReservasAsync(pedido.Id,sedeOrigen,reservasAceptadas,rabbit);
            }
        }
    }
    // Confirma el descuento en todas las sedes que reservaron productos para el pedido.
    // Puede repetirse: el servicio de cada sede responde OK si ya había confirmado.
    public static async Task ConfirmarReservasAsync(Pedido pedido,string sedeOrigen,RabbitMqService rabbit)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        ArgumentNullException.ThrowIfNull(rabbit);
        if (pedido.SedesParticipantes is null || pedido.SedesParticipantes.Length == 0)
        {
            throw new InvalidOperationException($"El pedido {pedido.Id} no tiene sedes participantes registradas.");
        }
        // Cada sede descuenta únicamente las unidades que reservó para este pedido.
        foreach (string sedeDestino in pedido.SedesParticipantes)
        {
            MensajeRabbit respuesta = await EnviarComandoReservaAsync(pedido.Id,sedeOrigen,sedeDestino,
                "CONFIRMAR_DESCUENTO",
                rabbit);
            // No se registra la entrega/venta si una sede no confirmó.
            if (respuesta.Tipo != "DESCUENTO_OK" || respuesta.Aceptada != true)
            {
                throw new InvalidOperationException($"La sede {sedeDestino} no confirmó el descuento: " +
                    respuesta.MensajeRespuesta);
            }
        }
    }
    // Libera las reservas de todas las sedes participantes si el pedido no se puede entregar.
    public static async Task CancelarReservasDePedidoAsync(Pedido pedido,string sedeOrigen,RabbitMqService rabbit)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        ArgumentNullException.ThrowIfNull(rabbit);
        // Si no hay sedes guardadas, no hay reservas distribuidas que cancelar.
        if (pedido.SedesParticipantes is null)
            return;
        foreach (string sedeDestino in pedido.SedesParticipantes)
        {
            MensajeRabbit respuesta = await EnviarComandoReservaAsync(
                pedido.Id,
                sedeOrigen,
                sedeDestino,
                "CANCELAR_RESERVA",
                rabbit);
            if (respuesta.Tipo != "RESERVA_CANCELADA" || respuesta.Aceptada != true)
            {
                throw new InvalidOperationException($"La sede {sedeDestino} no liberó la reserva: " +respuesta.MensajeRespuesta);
            }
        }
    }
    // Construye el mensaje de confirmación/cancelación y espera la respuesta de la sede.
    private static Task<MensajeRabbit> EnviarComandoReservaAsync(string pedidoId,string sedeOrigen,
        string sedeDestino,
        string tipo,
        RabbitMqService rabbit)
    {
        var solicitud = new MensajeRabbit
        {
            Tipo = tipo,
            PedidoId = pedidoId,
            SedeOrigen = sedeOrigen,
            SedeDestino = sedeDestino,
            // La sede receptora encuentra los detalles guardados en su ReservaTemporal
            // usando PedidoId, por eso no hay que enviar los productos otra vez.
            Detalles = Array.Empty<DetallePedido>()
        };
        return rabbit.SolicitarRespuestaAsync(solicitud,TimeSpan.FromSeconds(5));
    }
    public static (Pedido[] Pedidos, Venta[] Ventas, Venta VentaCreada)//Regista las entregas
        RegistrarEntrega(string pedidoId,Pedido[] pedidos,Venta[] ventas,string sedeId,int tiempoTrasladoMinutos,string rutaArchivoPedidos,string rutaArchivoVentas)
    {
        int indicePedido = -1;
        for (int i = 0; i < pedidos.Length; i++) // busca el indice del pedido
        {
            if (pedidos[i].Id == pedidoId)
            {
                indicePedido = i;
                break;
            }
        }
        if (indicePedido < 0) // Tira error si el indice no cumple
            throw new KeyNotFoundException($"No existe el pedido {pedidoId}.");
        Pedido pedido = pedidos[indicePedido];
        if (pedido.Estado != "Pendiente") //Verifica si esta en pendiente
            throw new InvalidOperationException("Solo se puede entregar un pedido Pendiente.");
        foreach (Venta ventaExistente in ventas) //Busca que el pedido no se haya vendido
        {
            if (ventaExistente.PedidoId == pedidoId)
                throw new InvalidOperationException($"El pedido {pedidoId} ya tiene una venta.");
        }
        decimal montoTotal = 0;
        foreach (DetallePedido detalle in pedido.Detalles) //calcula el monto
            montoTotal += detalle.Cantidad * detalle.PrecioUnitario;
        var venta = new Venta //Crea la venta
        {
            Id = Guid.NewGuid().ToString(),
            PedidoId = pedido.Id,
            SedeId = sedeId,
            Fecha = DateTime.Now,
            Detalles = pedido.Detalles,
            MontoTotal = montoTotal,
            TiempoTrasladoMinutos = tiempoTrasladoMinutos
        };
        pedido.Estado = "Entregado"; //Pone el pedido en Entregado y lo actualiza
        Pedido[] pedidosActualizados = (Pedido[])pedidos.Clone();
        Venta[] ventasActualizadas = Agregar(ventas, venta);
        PersistenceService.Guardar(rutaArchivoPedidos, pedidosActualizados);
        PersistenceService.Guardar(rutaArchivoVentas, ventasActualizadas);
        return (pedidosActualizados, ventasActualizadas, venta);
    }

    private static bool HayStockLocalSuficiente(DetallePedido[] detalles,ExistenciaSede[] inventario)
    { //Busca si hay stock 
        for (int i = 0; i < detalles.Length; i++)
        {
            bool productoYaRevisado = false;
            for (int anterior = 0; anterior < i; anterior++)
            {
                if (inventarioProductoIgual(detalles[anterior], detalles[i]))
                {
                    productoYaRevisado = true;
                    break;
                }
            }
            if (productoYaRevisado)
                continue;
            int cantidadSolicitada = 0;
            for (int j = 0; j < detalles.Length; j++)
            {
                if (inventarioProductoIgual(detalles[j], detalles[i]))
                    cantidadSolicitada += detalles[j].Cantidad;
            }
            int cantidadDisponible = 0;
            for (int j = 0; j < inventario.Length; j++)
            {
                if (string.Equals(
                    inventario[j].Producto,
                    detalles[i].CodigoProducto,
                    StringComparison.OrdinalIgnoreCase))
                {
                    cantidadDisponible += inventario[j].Cantidad;
                }
            }
            if (cantidadDisponible < cantidadSolicitada)
                return false;
        }
        return true;
    }
    private static bool inventarioProductoIgual(DetallePedido primero,DetallePedido segundo) //Devuelve el inventario
    {
        return string.Equals(
            primero.CodigoProducto,
            segundo.CodigoProducto,
            StringComparison.OrdinalIgnoreCase);
    }
    private static T[] Agregar<T>(T[] arreglo, T elemento) //Agrega el elemento al arreglo dinamico
    {
        var nuevoArreglo = new ArregloDinamico<T>();
        foreach (T existente in arreglo)
            nuevoArreglo.Agregar(existente);
        nuevoArreglo.Agregar(elemento);
        return nuevoArreglo.AArreglo();
    }
    // Comprueba que el pedido tenga destino, detalles y cantidades/precios válidos.
    private static bool PedidoDistribuidoValido(Pedido pedido)
    {
        if (string.IsNullOrWhiteSpace(pedido.Destino) ||
            pedido.Detalles is null ||
            pedido.Detalles.Length == 0)
        {
            return false;
        }
        foreach (DetallePedido detalle in pedido.Detalles)
        {
            if (detalle is null ||
                string.IsNullOrWhiteSpace(detalle.CodigoProducto) ||
                detalle.Cantidad <= 0 ||
                detalle.PrecioUnitario < 0)
            {
                return false;
            }
        }
        return true;
    }
    // Crea un plan que indica qué cantidad de cada producto solicitar a cada sede.
    // Devuelve null si el catálogo no conoce algún producto o el stock global
    // registrado no alcanza para cubrir el pedido.
    private static ReservaSedePlan[]? CrearPlanesDeReserva(DetallePedido[] detalles,GlobalStockProducto[] catalogo)
    {
        ReservaSedePlan[] planes = Array.Empty<ReservaSedePlan>();
        for (int i = 0; i < detalles.Length; i++)
        {
            string codigo = detalles[i].CodigoProducto;
            // Un producto repetido se planifica una sola vez, sumando sus líneas.
            bool yaPlanificado = false;
            for (int anterior = 0; anterior < i; anterior++)
            {
                if (string.Equals(
                    detalles[anterior].CodigoProducto,
                    codigo,
                    StringComparison.OrdinalIgnoreCase))
                {
                    yaPlanificado = true;
                    break;
                }
            }
            if (yaPlanificado)
                continue;
            // Busca ese producto en el catálogo global.
            GlobalStockProducto? producto = null;
            foreach (GlobalStockProducto candidato in catalogo)
            {
                if (string.Equals(candidato.Codigo,codigo,StringComparison.OrdinalIgnoreCase))
                {
                    producto = candidato;
                    break;
                }
            }
            if (producto is null)
                return null;
            int pendiente = SumarCantidadSolicitada(detalles, codigo);
            // Recorre las sedes que el catálogo indica que podrían aportar stock.
            foreach (GlobalStockSede existencia in producto.StockGlobal)
            {
                if (pendiente == 0)
                    break;
                if (existencia.Cantidad <= 0)
                    continue;
                int cantidadAsignada = Math.Min(pendiente, existencia.Cantidad);
                // Agrupa los detalles que deben enviarse a la misma sede.
                int indicePlan = BuscarPlan(planes, existencia.IdSede);
                if (indicePlan < 0)
                {
                    planes = Agregar(planes, new ReservaSedePlan
                    {
                        SedeId = existencia.IdSede,
                        Detalles = Array.Empty<DetallePedido>()
                    });
                    indicePlan = planes.Length - 1;
                }
                // El precio no interviene en la reserva; solo código y cantidad.
                planes[indicePlan].Detalles =
                    Agregar(planes[indicePlan].Detalles, new DetallePedido
                    {
                        CodigoProducto = codigo,
                        Cantidad = cantidadAsignada,
                        PrecioUnitario = 0
                    });
                pendiente -= cantidadAsignada;
            }
            // Si el catálogo no muestra suficientes unidades, no se envían reservas.
            if (pendiente > 0)
                return null;
        }
        return planes;
    }
    // Suma las cantidades solicitadas para un producto, incluso si aparece
    // en varias líneas del pedido.
    private static int SumarCantidadSolicitada(DetallePedido[] detalles,string codigoProducto)
    {
        int total = 0;
        foreach (DetallePedido detalle in detalles)
        {
            if (string.Equals(detalle.CodigoProducto,codigoProducto,StringComparison.OrdinalIgnoreCase))
            {
                total += detalle.Cantidad;
            }
        }
        return total;
    }
    // Encuentra el plan existente de una sede; devuelve -1 si aún no hay uno.
    private static int BuscarPlan(ReservaSedePlan[] planes, string sedeId)
    {
        for (int i = 0; i < planes.Length; i++)
        {
            if (string.Equals(
                planes[i].SedeId,
                sedeId,
                StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    // Cancela todas las reservas que aceptaron las sedes antes de un fallo.
    private static async Task CancelarReservasAsync(
        string pedidoId,
        string sedeOrigen,
        ReservaSedePlan[] reservasAceptadas,
        RabbitMqService rabbit)
    {
        foreach (ReservaSedePlan plan in reservasAceptadas)
        {
            var solicitudCancelacion = new MensajeRabbit
            {
                Tipo = "CANCELAR_RESERVA",
                PedidoId = pedidoId,
                SedeOrigen = sedeOrigen,
                SedeDestino = plan.SedeId,
                Detalles = Array.Empty<DetallePedido>()
            };
            // Esperar confirmación permite detectar si la reserva no se liberó.
            MensajeRabbit respuesta = await rabbit.SolicitarRespuestaAsync(
                solicitudCancelacion,
                TimeSpan.FromSeconds(5));
            if (respuesta.Tipo != "RESERVA_CANCELADA" || respuesta.Aceptada != true)
            {
                throw new InvalidOperationException($"No se pudo liberar la reserva del pedido {pedidoId} " +
                    $"en la sede {plan.SedeId}: {respuesta.MensajeRespuesta}");
            }
        }
    }
    // Agrega el pedido al historial y persiste el nuevo arreglo en JSON.
    private static Pedido[] GuardarPedido(
        Pedido pedido,
        Pedido[] historial,
        string rutaArchivoPedidos)
    {
        Pedido[] actualizado = Agregar(historial, pedido);
        PersistenceService.Guardar(rutaArchivoPedidos, actualizado);
        return actualizado;
    }
    // Guarda el código de sede y las líneas que esa sede debe reservar.
    private sealed class ReservaSedePlan
    {
        public string SedeId { get; set; } = string.Empty;
        public DetallePedido[] Detalles { get; set; } = Array.Empty<DetallePedido>();
    }
}
using ConviTEC.Models;
using ConviTEC.Structures;
using System.Text.Json;
namespace ConviTEC.Services;

public sealed class InventoryReservationService
{
    // Evita que dos mensajes modifiquen el inventario a la vez en esta sede.
    private readonly SemaphoreSlim mutex = new(1, 1);

    // Existencias reales de esta sede.
    // Representa los productos locales sin perder nombre, precio ni categoría.
    private ProductoInventario[] inventario;
    private ArbolAVL arbolLocal = new();
    // Identificador de la sede dueña de este inventario.
    private readonly string sedeId;
    // Escribe/lee el mismo formato camelCase que usan los archivos JSON del proyecto.
    private static readonly JsonSerializerOptions opcionesInventario = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    // Reservas activas, confirmadas o canceladas de esta sede.
    private ReservaTemporal[] reservas;

    // Rutas de los archivos JSON que almacenan estos datos.
    private readonly string rutaInventario;
    private readonly string rutaReservas;
// Carga los productos y reservas de esta sede desde sus archivos.
    public InventoryReservationService(string rutaInventario,string rutaReservas,string sedeId)
    {
        this.rutaInventario = rutaInventario;
        this.rutaReservas = rutaReservas;
        this.sedeId = sedeId;
        // Un archivo ausente significa que todavía no hay inventario inicial.
        // Si sí existe, debe contener un arreglo JSON válido de ProductoInventario.
        if (File.Exists(rutaInventario))
        {
            string json = File.ReadAllText(rutaInventario);
            inventario = JsonSerializer.Deserialize<ProductoInventario[]>(json,opcionesInventario)
                ?? throw new InvalidDataException($"El inventario no contiene datos válidos: {rutaInventario}");
        }
        else
        {
            inventario = Array.Empty<ProductoInventario>();
        }
        // Las reservas mantienen su formato propio de ReservaTemporal.
        reservas = PersistenceService.Cargar<ReservaTemporal>(rutaReservas);
        ReconstruirArbolLocal();
    }

    public Producto[] ObtenerProductosLocales()
    {
        return arbolLocal.ArbolInOrder();
    }

    public async Task<ExistenciaSede> AgregarStockAsync(
        string codigo,
        int cantidadAgregar,
        GlobalStockProducto? infoCatalogo = null)
    {
        if (string.IsNullOrWhiteSpace(codigo))
            throw new ArgumentException("El código del producto es obligatorio.");
        if (cantidadAgregar <= 0)
            throw new ArgumentOutOfRangeException(nameof(cantidadAgregar), "La cantidad a agregar debe ser mayor a 0.");

        await mutex.WaitAsync();
        try
        {
            for (int i = 0; i < inventario.Length; i++)
            {
                if (!MismoProducto(inventario[i].Codigo, codigo))
                    continue;

                inventario[i].CantidadLocal += cantidadAgregar;
                GuardarInventario();
                return new ExistenciaSede
                {
                    IdSede = sedeId,
                    Producto = inventario[i].Codigo,
                    Cantidad = inventario[i].CantidadLocal
                };
            }

            var nuevo = new ProductoInventario
            {
                Codigo = infoCatalogo?.Codigo ?? codigo,
                Nombre = infoCatalogo?.Nombre ?? codigo,
                Descripcion = infoCatalogo?.Descripcion ?? string.Empty,
                Categoria = infoCatalogo?.Categoria ?? string.Empty,
                Precio = infoCatalogo?.Precio ?? 0,
                CantidadLocal = cantidadAgregar
            };
            inventario = Agregar(inventario, nuevo);
            GuardarInventario();

            return new ExistenciaSede
            {
                IdSede = sedeId,
                Producto = nuevo.Codigo,
                Cantidad = nuevo.CantidadLocal
            };
        }
        finally
        {
            mutex.Release();
        }
    }
    // Devuelve una copia para que otras partes no modifiquen el inventario interno directamente.
    // Devuelve una vista del inventario local en el formato que intercambian las sedes.
    public ExistenciaSede[] ObtenerInventario()
    {
        var existencias = new ExistenciaSede[inventario.Length];
        for (int i = 0; i < inventario.Length; i++)
        {
            existencias[i] = new ExistenciaSede
            {
                IdSede = sedeId,
                Producto = inventario[i].Codigo,
                Cantidad = inventario[i].CantidadLocal
            };
        }
        return existencias;
    }
// Actualiza el stock de un producto que ya pertenece al inventario local.
    public async Task<ExistenciaSede> ActualizarExistenciaAsync(
        ExistenciaSede existencia)
    {
        ArgumentNullException.ThrowIfNull(existencia);
        if (string.IsNullOrWhiteSpace(existencia.Producto))
            throw new ArgumentException("El código del producto es obligatorio.");
        if (!string.Equals(existencia.IdSede,sedeId,StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("La existencia debe pertenecer a esta sede.");
        }
        if (existencia.Cantidad < 0)
            throw new ArgumentOutOfRangeException(nameof(existencia),"La cantidad no puede ser negativa.");
        await mutex.WaitAsync();
        try
        {
            int reservadas = SumarReservasActivas(existencia.Producto);
            if (existencia.Cantidad < reservadas)
            {
                throw new InvalidOperationException($"No se puede dejar el inventario en {existencia.Cantidad}: " +
                    $"hay {reservadas} unidades reservadas.");
            }
            for (int i = 0; i < inventario.Length; i++)
            {
                if (!MismoProducto(inventario[i].Codigo, existencia.Producto))
                    continue;
                // Cambia solo la cantidad; mantiene los demás datos del producto.
                inventario[i].CantidadLocal = existencia.Cantidad;
                GuardarInventario();
                return new ExistenciaSede
                {
                    IdSede = sedeId,
                    Producto = inventario[i].Codigo,
                    Cantidad = inventario[i].CantidadLocal
                };
            }
            throw new InvalidOperationException($"El producto {existencia.Producto} no está en el inventario de {sedeId}.");
        }
        finally
        {
            mutex.Release();
        }
    }
    // Procesa una solicitud de reserva, confirmación o cancelación recibida por RabbitMQ.
    public async Task<MensajeRabbit> ProcesarSolicitudAsync(MensajeRabbit solicitud)
    {
        ArgumentNullException.ThrowIfNull(solicitud);
        // Solo una operación a la vez puede revisar y cambiar las reservas/stock.
        await mutex.WaitAsync();
        try
        {
            // Envía cada tipo de mensaje a la operación correspondiente.
            return solicitud.Tipo switch
            {
                "RESERVAR_STOCK" => Reservar(solicitud),
                "CONFIRMAR_DESCUENTO" => ConfirmarDescuento(solicitud),
                "CANCELAR_RESERVA" => CancelarReserva(solicitud),
                _ => CrearRespuesta(solicitud,"ERROR",false,$"Tipo de mensaje desconocido: {solicitud.Tipo}")
            };
        }
        finally
        {
            // Libera el acceso incluso si alguna operación produjo un error.
            mutex.Release();
        }
    }
    private MensajeRabbit Reservar(MensajeRabbit solicitud)
    {
        // Un pedido necesita ID para poder identificar y cancelar su reserva después.
        if (string.IsNullOrWhiteSpace(solicitud.PedidoId))
        {
            return CrearRespuesta(solicitud, "RESERVA_RECHAZADA", false, "Falta el ID del pedido.");
        }
        if (solicitud.Detalles is null || solicitud.Detalles.Length == 0)
        {
            return CrearRespuesta(solicitud, "RESERVA_RECHAZADA", false, "El pedido no contiene productos.");
        }
        // Si el mensaje se reenvió porque se perdió una respuesta, no reservamos dos veces.
        int indiceExistente = BuscarReserva(solicitud.PedidoId);
        if (indiceExistente >= 0)
        {
            ReservaTemporal existente = reservas[indiceExistente];
            if (existente.Estado == "Activa")
            {
                return CrearRespuesta(solicitud, "RESERVA_OK", true, "La reserva ya estaba activa.");
            }
            return CrearRespuesta(solicitud,"RESERVA_RECHAZADA",false,$"El pedido ya tiene una reserva en estado {existente.Estado}.");
        }
        // Revisa primero todo el pedido; no modifica nada si falta algún producto.
        if (!HayStockDisponible(solicitud.Detalles))
        {
            return CrearRespuesta(solicitud,"RESERVA_RECHAZADA",false,"La sede no tiene suficiente stock disponible.");
        }
        // Aparta temporalmente las unidades. Todavía no las descuenta del inventario.
        reservas = Agregar(reservas, new ReservaTemporal
        {
            PedidoId = solicitud.PedidoId,
            Detalles = CopiarDetalles(solicitud.Detalles),
            Estado = "Activa"
        });
        // Guarda la reserva para que no se pierda si la API se reinicia.
        PersistenceService.Guardar(rutaReservas, reservas);
        return CrearRespuesta(solicitud, "RESERVA_OK", true, "Stock reservado temporalmente.");
    }
    private MensajeRabbit ConfirmarDescuento(MensajeRabbit solicitud)
    {
        int indice = BuscarReserva(solicitud.PedidoId);
        if (indice < 0)
        {
            return CrearRespuesta(solicitud, "DESCUENTO_RECHAZADO", false, "No existe la reserva.");
        }
        ReservaTemporal reserva = reservas[indice];
        // Repetir una confirmación no vuelve a descontar el stock.
        if (reserva.Estado == "Confirmada")
        {
            return CrearRespuesta(solicitud, "DESCUENTO_OK", true, "El descuento ya estaba confirmado.");
        }
        if (reserva.Estado != "Activa")
        {
            return CrearRespuesta(
                solicitud,
                "DESCUENTO_RECHAZADO",
                false,
                $"La reserva está en estado {reserva.Estado}.");
        }
        // Confirma que el inventario no haya sido alterado desde que se reservó.
        if (!HayExistenciaReal(reserva.Detalles))
        {
            return CrearRespuesta(
                solicitud,
                "DESCUENTO_RECHAZADO",
                false,
                "El inventario cambió y ya no alcanza para confirmar.");
        }
        // Ahora sí descuenta las unidades apartadas.
        Descontar(reserva.Detalles);
        // Marca el pedido para impedir un segundo descuento por mensajes repetidos.
        reserva.Estado = "Confirmada";
        // Persiste ambos cambios locales.
        GuardarInventario();
        PersistenceService.Guardar(rutaReservas, reservas);
        return CrearRespuesta(
            solicitud, "DESCUENTO_OK", true, "Descuento confirmado.");
    }
    private MensajeRabbit CancelarReserva(MensajeRabbit solicitud)
    {
        int indice = BuscarReserva(solicitud.PedidoId);
        // Cancelar una reserva inexistente o ya cancelada no cambia stock.
        if (indice < 0 || reservas[indice].Estado == "Cancelada")
        {
            return CrearRespuesta(
                solicitud, "RESERVA_CANCELADA", true, "No había reserva activa que liberar.");
        }
        if (reservas[indice].Estado == "Confirmada")
        {
            return CrearRespuesta(
                solicitud,
                "RESERVA_CANCELADA",
                false,
                "La reserva ya fue confirmada y el stock descontado.");
        }
        // Cambiar el estado libera esas cantidades para otros pedidos.
        reservas[indice].Estado = "Cancelada";
        PersistenceService.Guardar(rutaReservas, reservas);
        return CrearRespuesta(
            solicitud, "RESERVA_CANCELADA", true, "Reserva liberada.");
    }
    // Comprueba si este pedido cabe en el stock disponible de la sede.
    // Compara lo solicitado con las existencias físicas menos las unidades
    // apartadas por otras reservas activas. Los productos repetidos se suman
    // y se revisan una sola vez.
    private bool HayStockDisponible(DetallePedido[] detalles)
    {
        for (int i = 0; i < detalles.Length; i++)
        {
            DetallePedido detalle = detalles[i];
            if (detalle is null ||
                string.IsNullOrWhiteSpace(detalle.CodigoProducto) ||
                detalle.Cantidad <= 0)
            {
                return false;
            }
            // Si el producto ya apareció antes, ya revisamos su cantidad total.
            bool yaRevisado = false;
            for (int anterior = 0; anterior < i; anterior++)
            {
                if (MismoProducto(detalles[anterior].CodigoProducto, detalle.CodigoProducto))
                {
                    yaRevisado = true;
                    break;
                }
            }
            if (yaRevisado)
                continue;
            int solicitado = SumarDetalles(detalles, detalle.CodigoProducto);
            int existencia = SumarInventario(detalle.CodigoProducto);
            int apartado = SumarReservasActivas(detalle.CodigoProducto);
            // El stock utilizable es lo que hay menos lo apartado para otros pedidos.
            if (existencia - apartado < solicitado)
                return false;
        }
        return true;
    }
    // Comprueba que todavía exista físicamente la cantidad necesaria para
    // confirmar la reserva. Se vuelve a validar antes de descontar el stock.
    private bool HayExistenciaReal(DetallePedido[] detalles)
    {
        for (int i = 0; i < detalles.Length; i++)
        {
            bool yaRevisado = false;
            for (int anterior = 0; anterior < i; anterior++)
            {
                if (MismoProducto(detalles[anterior].CodigoProducto, detalles[i].CodigoProducto))
                {
                    yaRevisado = true;
                    break;
                }
            }
            if (!yaRevisado &&SumarInventario(detalles[i].CodigoProducto) <SumarDetalles(detalles, detalles[i].CodigoProducto))
            {
                return false;
            }
        }
        return true;
    }
    // Suma todas las líneas que corresponden al mismo código de producto.
    // Así se consideran juntas las cantidades si un producto se repite
    // en varios detalles del pedido.
    private int SumarDetalles(DetallePedido[] detalles, string codigoProducto)
    {
        int total = 0;
        foreach (DetallePedido detalle in detalles)
        {
            if (MismoProducto(detalle.CodigoProducto, codigoProducto))
                total += detalle.Cantidad;
        }
        return total;
    }
    // Suma las unidades físicas del producto en todo el inventario local.
    // Se recorren todas las filas porque podría haber más de una por producto.
// Suma las unidades locales de un código de producto usando el árbol AVL.
    private int SumarInventario(string codigoProducto)
    {
        Producto? nodo = arbolLocal.Buscar(codigoProducto);
        if (nodo is not null)
            return nodo.CantidadLocal;

        int total = 0;
        foreach (ProductoInventario producto in inventario)
        {
            if (MismoProducto(producto.Codigo, codigoProducto))
                total += producto.CantidadLocal;
        }
        return total;
    }
    // Cuenta las unidades de este producto apartadas por reservas activas.
    // Las reservas confirmadas o canceladas ya no se consideran apartadas.
    private int SumarReservasActivas(string codigoProducto)
    {
        int total = 0;
        foreach (ReservaTemporal reserva in reservas)
        {
            if (reserva.Estado != "Activa")
                continue;
            foreach (DetallePedido detalle in reserva.Detalles)
            {
                if (MismoProducto(detalle.CodigoProducto, codigoProducto))
                    total += detalle.Cantidad;
            }
        }
        return total;
    }
    // Descuenta la cantidad solicitada recorriendo las existencias locales.
    // Si está repartida en varias filas, resta de cada una hasta completar
    // la cantidad del detalle.
    // Descuenta las unidades de las filas locales que coincidan con el producto.
    private void Descontar(DetallePedido[] detalles)
    {
        foreach (DetallePedido detalle in detalles)
        {
            int porDescontar = detalle.Cantidad;
            for (int i = 0; i < inventario.Length && porDescontar > 0; i++)
            {
                if (!MismoProducto(inventario[i].Codigo, detalle.CodigoProducto))
                    continue;
                int descontado = Math.Min(inventario[i].CantidadLocal,porDescontar);
                inventario[i].CantidadLocal -= descontado;
                porDescontar -= descontado;
            }
        }
    }
    // Busca la reserva usando el ID del pedido. Devuelve su posición en el
    // arreglo, o -1 si todavía no existe una reserva para ese pedido.
    private int BuscarReserva(string pedidoId)
    {
        for (int i = 0; i < reservas.Length; i++)
        {
            if (reservas[i].PedidoId == pedidoId)
                return i;
        }
        return -1;
    }
    // Crea una respuesta conservando los IDs del pedido y de la solicitud.
    // Así, quien envió el mensaje puede relacionar la respuesta recibida
    // con la operación original.
    private static MensajeRabbit CrearRespuesta(
        MensajeRabbit solicitud,
        string tipo,
        bool aceptada,
        string mensaje)
    {
        return new MensajeRabbit
        {
            Tipo = tipo,
            PedidoId = solicitud.PedidoId,
            SolicitudId = solicitud.SolicitudId,
            CorrelationId = solicitud.CorrelationId,
            Aceptada = aceptada,
            MensajeRespuesta = mensaje
        };
    }
    // Copia los detalles para que la reserva guardada no dependa del arreglo
    // que llegó originalmente en el mensaje.
    private static DetallePedido[] CopiarDetalles(DetallePedido[] detalles)
    {
        var copia = new DetallePedido[detalles.Length];
        for (int i = 0; i < detalles.Length; i++)
        {
            copia[i] = new DetallePedido
            {
                CodigoProducto = detalles[i].CodigoProducto,
                Cantidad = detalles[i].Cantidad,
                PrecioUnitario = detalles[i].PrecioUnitario
            };
        }
        return copia;
    }
    // Crea un arreglo nuevo, copia sus elementos y agrega el elemento final.
    // Se mantiene el uso de arreglos en lugar de List<T>.
    private static T[] Agregar<T>(T[] arreglo, T elemento)
    {
        // Copia el arreglo y deja un espacio al final para el nuevo elemento.
        var resultado = new T[arreglo.Length + 1];
        Array.Copy(arreglo, resultado, arreglo.Length);
        resultado[^1] = elemento;
        return resultado;
    }
    // Compara los códigos sin distinguir mayúsculas y minúsculas; por ejemplo,
    // "aa01" y "AA01" se consideran el mismo producto.
    private static bool MismoProducto(string primero, string segundo)
    {
        return string.Equals(primero,segundo,StringComparison.OrdinalIgnoreCase);
    }
    // Guarda ProductoInventario con el formato camelCase del Inventario.json local.
    private void GuardarInventario()
    {
        ReconstruirArbolLocal();
        string? carpeta = Path.GetDirectoryName(rutaInventario);
        if (!string.IsNullOrEmpty(carpeta))
            Directory.CreateDirectory(carpeta);
        string json = JsonSerializer.Serialize(inventario, opcionesInventario);
        File.WriteAllText(rutaInventario, json);
    }

    private void ReconstruirArbolLocal()
    {
        var nuevoArbol = new ArbolAVL();
        for (int i = 0; i < inventario.Length; i++)
        {
            ProductoInventario item = inventario[i];
            if (string.IsNullOrWhiteSpace(item.Codigo))
                continue;

            nuevoArbol.Insertar(new Producto
            {
                Codigo = item.Codigo,
                Nombre = item.Nombre,
                Descripcion = item.Descripcion,
                Categoria = item.Categoria,
                Precio = (double)item.Precio,
                CantidadLocal = item.CantidadLocal
            });
        }
        arbolLocal = nuevoArbol;
    }
}
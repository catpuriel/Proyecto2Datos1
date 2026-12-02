using ConviTEC.Models;

namespace ConviTEC.Services;

public sealed class InventoryReservationService
{
    // Evita que dos mensajes modifiquen las reservas/inventario a la vez en esta sede.
    private readonly SemaphoreSlim mutex = new(1, 1);

    // Fuente única de verdad del Árbol AVL, stock local, reservas activas y espejo global.
    private readonly InventoryService servicioInventario;

    // Identificador de la sede dueña de este inventario.
    private readonly string sedeId;

    // Registro persistido por PedidoId (Activa, Confirmada, Cancelada) para idempotencia en RabbitMQ.
    private ReservaTemporal[] reservas;

    // Ruta del archivo JSON que almacena el historial de reservas por pedido.
    private readonly string rutaReservas;

    // Inicializa las reservas de esta sede enlazándolas con InventoryService.
    public InventoryReservationService(InventoryService servicioInventario, string rutaReservas, string sedeId)
    {
        ArgumentNullException.ThrowIfNull(servicioInventario);
        this.servicioInventario = servicioInventario;
        this.rutaReservas = rutaReservas;
        this.sedeId = sedeId;

        reservas = PersistenceService.Cargar<ReservaTemporal>(rutaReservas);

        // Si la sede se reinició con reservas en estado Activa, las rehidratamos en InventoryService.
        foreach (ReservaTemporal reserva in reservas)
        {
            if (reserva.Estado != "Activa" || reserva.Detalles is null)
                continue;

            foreach (DetallePedido detalle in reserva.Detalles)
            {
                if (detalle is not null &&
                    !string.IsNullOrWhiteSpace(detalle.CodigoProducto) &&
                    detalle.Cantidad > 0)
                {
                    this.servicioInventario.ReservarStockTemporal(detalle.CodigoProducto, detalle.Cantidad);
                }
            }
        }
    }

    public Producto[] ObtenerProductosLocales()
    {
        return servicioInventario.ObtenerCatalogoLocal();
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
            return servicioInventario.AgregarStockLocal(codigo, cantidadAgregar);
        }
        finally
        {
            mutex.Release();
        }
    }

    // Devuelve una vista de las existencias físicas actuales desde el Árbol AVL de InventoryService.
    public ExistenciaSede[] ObtenerInventario()
    {
        Producto[] productos = servicioInventario.ObtenerCatalogoLocal();
        var existencias = new ExistenciaSede[productos.Length];
        for (int i = 0; i < productos.Length; i++)
        {
            existencias[i] = new ExistenciaSede
            {
                IdSede = sedeId,
                Producto = productos[i].Codigo,
                Cantidad = productos[i].CantidadLocal
            };
        }
        return existencias;
    }

    // Actualiza el stock exacto de un producto local existente respetando reservas activas.
    public async Task<ExistenciaSede> ActualizarExistenciaAsync(ExistenciaSede existencia)
    {
        ArgumentNullException.ThrowIfNull(existencia);
        if (string.IsNullOrWhiteSpace(existencia.Producto))
            throw new ArgumentException("El código del producto es obligatorio.");
        if (!string.Equals(existencia.IdSede, sedeId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("La existencia debe pertenecer a esta sede.");
        if (existencia.Cantidad < 0)
            throw new ArgumentOutOfRangeException(nameof(existencia), "La cantidad no puede ser negativa.");

        await mutex.WaitAsync();
        try
        {
            return servicioInventario.ActualizarStockExactoLocal(existencia.Producto, existencia.Cantidad);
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
        await mutex.WaitAsync();
        try
        {
            return solicitud.Tipo switch
            {
                "RESERVAR_STOCK" => Reservar(solicitud),
                "CONFIRMAR_DESCUENTO" => ConfirmarDescuento(solicitud),
                "CANCELAR_RESERVA" => CancelarReserva(solicitud),
                _ => CrearRespuesta(solicitud, "ERROR", false, $"Tipo de mensaje desconocido: {solicitud.Tipo}")
            };
        }
        finally
        {
            mutex.Release();
        }
    }

    private MensajeRabbit Reservar(MensajeRabbit solicitud)
    {
        if (string.IsNullOrWhiteSpace(solicitud.PedidoId))
            return CrearRespuesta(solicitud, "RESERVA_RECHAZADA", false, "Falta el ID del pedido.");

        if (solicitud.Detalles is null || solicitud.Detalles.Length == 0)
            return CrearRespuesta(solicitud, "RESERVA_RECHAZADA", false, "El pedido no contiene productos.");

        int indiceExistente = BuscarReserva(solicitud.PedidoId);
        if (indiceExistente >= 0)
        {
            ReservaTemporal existente = reservas[indiceExistente];
            if (existente.Estado == "Activa")
                return CrearRespuesta(solicitud, "RESERVA_OK", true, "La reserva ya estaba activa.");

            return CrearRespuesta(
                solicitud,
                "RESERVA_RECHAZADA",
                false,
                $"El pedido ya tiene una reserva en estado {existente.Estado}.");
        }

        // Valida primero todo el lote contra el stock disponible en InventoryService.
        if (!HayStockDisponible(solicitud.Detalles))
        {
            return CrearRespuesta(
                solicitud,
                "RESERVA_RECHAZADA",
                false,
                "La sede no tiene suficiente stock disponible.");
        }

        // Reserva atómica en InventoryService (con rollback inmediato si alguna línea fallara).
        for (int i = 0; i < solicitud.Detalles.Length; i++)
        {
            DetallePedido det = solicitud.Detalles[i];
            if (!servicioInventario.ReservarStockTemporal(det.CodigoProducto, det.Cantidad))
            {
                for (int prev = 0; prev < i; prev++)
                {
                    servicioInventario.LiberarReserva(
                        solicitud.Detalles[prev].CodigoProducto,
                        solicitud.Detalles[prev].Cantidad);
                }
                return CrearRespuesta(
                    solicitud,
                    "RESERVA_RECHAZADA",
                    false,
                    "La sede no tiene suficiente stock disponible.");
            }
        }

        reservas = Agregar(reservas, new ReservaTemporal
        {
            PedidoId = solicitud.PedidoId,
            Detalles = CopiarDetalles(solicitud.Detalles),
            Estado = "Activa"
        });

        PersistenceService.Guardar(rutaReservas, reservas);
        return CrearRespuesta(solicitud, "RESERVA_OK", true, "Stock reservado temporalmente.");
    }

    private MensajeRabbit ConfirmarDescuento(MensajeRabbit solicitud)
    {
        int indice = BuscarReserva(solicitud.PedidoId);
        if (indice < 0)
            return CrearRespuesta(solicitud, "DESCUENTO_RECHAZADO", false, "No existe la reserva.");

        ReservaTemporal reserva = reservas[indice];

        if (reserva.Estado == "Confirmada")
            return CrearRespuesta(solicitud, "DESCUENTO_OK", true, "El descuento ya estaba confirmado.");

        if (reserva.Estado != "Activa")
        {
            return CrearRespuesta(
                solicitud,
                "DESCUENTO_RECHAZADO",
                false,
                $"La reserva está en estado {reserva.Estado}.");
        }

        if (!HayExistenciaReal(reserva.Detalles))
        {
            return CrearRespuesta(
                solicitud,
                "DESCUENTO_RECHAZADO",
                false,
                "El inventario cambió y ya no alcanza para confirmar.");
        }

        // Descuenta definitivamente del Árbol AVL y guarda Inventario.json usando InventoryService.
        Descontar(reserva.Detalles);
        reserva.Estado = "Confirmada";
        PersistenceService.Guardar(rutaReservas, reservas);

        return CrearRespuesta(
            solicitud,
            "DESCUENTO_OK",
            true,
            "Descuento confirmado.",
            CopiarDetalles(reserva.Detalles));
    }

    private MensajeRabbit CancelarReserva(MensajeRabbit solicitud)
    {
        int indice = BuscarReserva(solicitud.PedidoId);
        if (indice < 0 || reservas[indice].Estado == "Cancelada")
        {
            return CrearRespuesta(
                solicitud,
                "RESERVA_CANCELADA",
                true,
                "No había reserva activa que liberar.");
        }

        if (reservas[indice].Estado == "Confirmada")
        {
            return CrearRespuesta(
                solicitud,
                "RESERVA_CANCELADA",
                false,
                "La reserva ya fue confirmada y el stock descontado.");
        }

        foreach (DetallePedido detalle in reservas[indice].Detalles)
        {
            servicioInventario.LiberarReserva(detalle.CodigoProducto, detalle.Cantidad);
        }

        reservas[indice].Estado = "Cancelada";
        PersistenceService.Guardar(rutaReservas, reservas);

        return CrearRespuesta(solicitud, "RESERVA_CANCELADA", true, "Reserva liberada.");
    }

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
            if (!servicioInventario.TieneStockLocal(detalle.CodigoProducto, solicitado))
                return false;
        }
        return true;
    }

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
            if (!yaRevisado && SumarInventario(detalles[i].CodigoProducto) < SumarDetalles(detalles, detalles[i].CodigoProducto))
            {
                return false;
            }
        }
        return true;
    }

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

    private int SumarInventario(string codigoProducto)
    {
        return servicioInventario.BuscarProductoLocal(codigoProducto)?.CantidadLocal ?? 0;
    }

    private void Descontar(DetallePedido[] detalles)
    {
        foreach (DetallePedido detalle in detalles)
        {
            servicioInventario.ConfirmarReserva(detalle.CodigoProducto, detalle.Cantidad);
        }
    }

    private int BuscarReserva(string pedidoId)
    {
        for (int i = 0; i < reservas.Length; i++)
        {
            if (reservas[i].PedidoId == pedidoId)
                return i;
        }
        return -1;
    }

    private static MensajeRabbit CrearRespuesta(
        MensajeRabbit solicitud,
        string tipo,
        bool aceptada,
        string mensaje,
        DetallePedido[]? detalles = null)
    {
        return new MensajeRabbit
        {
            Tipo = tipo,
            PedidoId = solicitud.PedidoId,
            SolicitudId = solicitud.SolicitudId,
            CorrelationId = solicitud.CorrelationId,
            Aceptada = aceptada,
            MensajeRespuesta = mensaje,
            Detalles = detalles ?? Array.Empty<DetallePedido>()
        };
    }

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

    private static T[] Agregar<T>(T[] arreglo, T elemento)
    {
        var resultado = new T[arreglo.Length + 1];
        Array.Copy(arreglo, resultado, arreglo.Length);
        resultado[^1] = elemento;
        return resultado;
    }

    private static bool MismoProducto(string primero, string segundo)
    {
        return string.Equals(primero, segundo, StringComparison.OrdinalIgnoreCase);
    }
}

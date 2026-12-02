using ConviTEC.Models;
using ConviTEC.Services;
using ConviTEC.Structures;
using ConviTEC.Algorithms;

var builder = WebApplication.CreateBuilder(args); //Prepara aplicación web en donde se estara el proyecto

string sede = ObtenerArgumento(args, "--sede"); //busca sede
string id = ObtenerArgumento(args, "--id"); //busca id
string puertoTexto = ObtenerArgumento(args, "--port"); // busca port

if (!int.TryParse(puertoTexto, out int puerto) || puerto is < 1 or > 65535) //Verifica que el puerto sea un número válido
{
    throw new ArgumentException("--port debe ser un puerto válido.");
}

builder.WebHost.UseUrls($"http://localhost:{puerto}");//Configura puerto y dirección

string carpetaDatos = Path.Combine(builder.Environment.ContentRootPath, "Data", id);
Directory.CreateDirectory(carpetaDatos);

// Cada sede mantiene su propia copia aislada del catálogo global (RNF #14).
string rutaStockGlobalSemilla = Path.Combine(builder.Environment.ContentRootPath, "Data", "globalStock.json");
string rutaStockGlobal = Path.Combine(carpetaDatos, "globalStock.json");
if (!File.Exists(rutaStockGlobal) && File.Exists(rutaStockGlobalSemilla))
{
    File.Copy(rutaStockGlobalSemilla, rutaStockGlobal);
}

// El servicio será la fuente de verdad para el inventario local y sus reservas.
string rutaInventario = Path.Combine(carpetaDatos, "Inventario.json");
var servicioInventario = new InventoryService(id, rutaInventario, rutaStockGlobal);
var servicioStockGlobal = new GlobalStockService(rutaStockGlobal);

string rutaReservas = Path.Combine(carpetaDatos, "Reservas.json");
var servicioReservas = new InventoryReservationService(servicioInventario, rutaReservas, id);
// La variable se conserva mientras conectamos también los endpoints de inventario.
ExistenciaSede[] inventario = servicioReservas.ObtenerInventario();

Pedido[] pedidos = PersistenceService.Cargar<Pedido>(
    Path.Combine(carpetaDatos, "Pedidos.json")
);
Venta[] ventas = PersistenceService.Cargar<Venta>(
    Path.Combine(carpetaDatos, "ventas.json")
);
Graph grafo = Graph.LoadFromJson(
    Path.Combine(builder.Environment.ContentRootPath, "Data", "rutas.json"));

string ubicacionSede = id.ToUpperInvariant() switch
{
    "LIB" => "Liberia",
    "ALA" => "Alajuela",
    "SJ" or "SAN" => "San José",
    "LIM" => "Limón",
    _ => sede
};

var servicioRutas = new RoutingService(grafo, ubicacionSede);
var servicioEstadisticas = new StatsService();

var app = builder.Build(); // Crea la aplicación
var rabbit = new RabbitMqService();
await rabbit.IniciarAsync(id);

await rabbit.EscucharAsync(id, async mensaje =>
{
    // El endpoint de prueba no es una solicitud de reserva y no espera respuesta.
    if (mensaje.Tipo == "PRUEBA")
    {
        Console.WriteLine($"Llegó mensaje de prueba para el pedido {mensaje.PedidoId}");
        return;
    }
    // Solo estos tipos son operaciones de reserva que requieren respuesta.
    bool esOperacionDeReserva =
        mensaje.Tipo == "RESERVAR_STOCK" ||
        mensaje.Tipo == "CONFIRMAR_DESCUENTO" ||
        mensaje.Tipo == "CANCELAR_RESERVA";
    if (!esOperacionDeReserva)
    {
        Console.WriteLine($"Tipo de mensaje no procesado: {mensaje.Tipo}");
        return;
    }
    // Valida y procesa la solicitud contra el inventario local de esta sede.
    MensajeRabbit respuesta =
        await servicioReservas.ProcesarSolicitudAsync(mensaje);
    // Devuelve RESERVA_OK/RECHAZADA, DESCUENTO_OK/RECHAZADO
    // o RESERVA_CANCELADA a la sede que hizo la solicitud.
    await rabbit.ResponderAsync(mensaje, respuesta);
    // Después de confirmar una reserva, refresca la vista local y difunde
    // las existencias actualizadas de los productos afectados.
    if (mensaje.Tipo == "CONFIRMAR_DESCUENTO" && respuesta.Aceptada == true)
    {
        DetallePedido[] detallesConfirmados = respuesta.Detalles is { Length: > 0 }
            ? respuesta.Detalles
            : mensaje.Detalles;
        inventario = servicioReservas.ObtenerInventario();
        foreach (ExistenciaSede existencia in inventario)
        {
            bool productoFueModificado = false;
            foreach (DetallePedido detalle in detallesConfirmados)
            {
                if (string.Equals(existencia.Producto, detalle.CodigoProducto, StringComparison.OrdinalIgnoreCase))
                {
                    productoFueModificado = true;
                    break;
                }
            }
            if (productoFueModificado)
            {
                servicioStockGlobal.Actualizar(existencia);
                await rabbit.PublicarActualizacionInventarioAsync(existencia);
            }
        }
    }
});

await rabbit.EscucharActualizacionesInventarioAsync(id, existencia =>
{
    // Actualiza la copia local del catálogo con la cantidad enviada por la sede dueña.
    servicioInventario.AplicarActualizacionGlobal(existencia.IdSede, existencia.Producto, existencia.Cantidad);
    servicioStockGlobal.Actualizar(existencia);
    Console.WriteLine(
        $"Catálogo actualizado: {existencia.Producto} en {existencia.IdSede}, " +
        $"cantidad {existencia.Cantidad}");
    return Task.CompletedTask;
});

//Permiten servir archivos estaticos
app.MapGet("/api/ventas", () => ventas);
app.MapGet("/api/ventas/estadisticas", () =>
{
    PedidoRendimiento[] rendimientos = servicioEstadisticas.ConstruirPedidosRendimientoDesdeVentas(ventas, pedidos);
    return servicioEstadisticas.ObtenerResumen(ventas, rendimientos);
});
app.MapGet("/api/pedidos/historial", () => pedidos);
app.MapGet("/api/pedidos/pendientes", () => FiltrarPendientes(pedidos));
// Siempre consulta el inventario local desde el Árbol AVL (InOrder con precios y existencias).
app.MapGet("/api/inventario/local", () => servicioInventario.ObtenerCatalogoLocal());
// Devuelve el catálogo global con las existencias conocidas por sede.
app.MapGet("/api/catalogo/global", () => servicioInventario.ObtenerCatalogoGlobal());
app.MapPost("/api/pedidos", async (Pedido nuevoPedido) =>
{
    try
    {
        // Valida el pedido, distribuye los productos entre las sedes
        // y espera sus respuestas de reserva por RabbitMQ.
        pedidos = await OrderService.CrearPedidoDistribuidoAsync(
            nuevoPedido,
            pedidos,
            id,
            servicioStockGlobal,
            rabbit,
            Path.Combine(carpetaDatos, "Pedidos.json"),
            destino => servicioRutas.ExplicarDestinoInalcanzable(
                ubicacionSede,
                destino));
        // Un pedido pendiente significa que todas las sedes necesarias
        // aceptaron reservar su parte.
        return nuevoPedido.Estado == "Pendiente"
            ? Results.Ok(nuevoPedido)
            : Results.Text(nuevoPedido.MotivoRechazo, "text/plain; charset=utf-8", statusCode: 400);
    }
    catch (InvalidOperationException error)
    {
        // Por ejemplo: ID duplicado o fallo al liberar una reserva.
        return Results.Conflict(error.Message);
    }
});

app.MapPost("/api/ventas", (Venta nuevaVenta) =>
{
    if (string.IsNullOrWhiteSpace(nuevaVenta.Id))
        return Results.BadRequest("La venta debe tener un identificador.");
    foreach (Venta venta in ventas)
    {
        if (venta.Id == nuevaVenta.Id)
            return Results.Conflict("Ya existe una venta con ese identificador.");
    }
    ventas = Agregar(ventas, nuevaVenta);
    PersistenceService.Guardar(Path.Combine(carpetaDatos, "ventas.json"), ventas);
    return Results.Ok(nuevaVenta);
});
app.MapPost("/api/inventario/local", async (ExistenciaSede existencia) =>
{
    // Evita que una sede modifique el inventario de otra.
    if (!string.Equals(existencia.IdSede, id, StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest("La existencia debe pertenecer a esta sede.");
    try
    {
        // Actualiza el inventario en el mismo servicio que usa RabbitMQ
        // para validar reservas.
        ExistenciaSede actualizada =
            await servicioReservas.ActualizarExistenciaAsync(existencia);
        // Refresca la copia que todavía utiliza el endpoint de pedidos local.
        inventario = servicioReservas.ObtenerInventario();
        // Avisa a las demás sedes que cambió este producto.
        servicioStockGlobal.Actualizar(actualizada);
        await rabbit.PublicarActualizacionInventarioAsync(actualizada);
        return Results.Ok(actualizada);
    }
    catch (ArgumentException error)
    {
        // Datos incorrectos enviados por el cliente.
        return Results.BadRequest(error.Message);
    }
    catch (InvalidOperationException error)
    {
        // El cambio chocaría con unidades ya apartadas en reservas activas.
        return Results.Conflict(error.Message);
    }
});

app.MapPost("/api/inventario/agregar", async (AgregarStockSolicitud? solicitud) =>
{
    if (solicitud is null || string.IsNullOrWhiteSpace(solicitud.Codigo))
        return Results.BadRequest("El código del producto es obligatorio.");

    int cantidadSumar = solicitud.CantidadAgregar > 0 ? solicitud.CantidadAgregar : solicitud.Cantidad;
    if (cantidadSumar <= 0)
        return Results.BadRequest("La cantidad a agregar debe ser mayor a 0.");

    try
    {
        ExistenciaSede actualizada = servicioInventario.AgregarStockLocal(solicitud.Codigo, cantidadSumar);
        servicioStockGlobal.Actualizar(actualizada);
        await rabbit.PublicarActualizacionInventarioAsync(actualizada);
        return Results.Ok(actualizada);
    }
    catch (ArgumentException error)
    {
        return Results.BadRequest(error.Message);
    }
    catch (InvalidOperationException error)
    {
        return Results.Conflict(error.Message);
    }
    catch (KeyNotFoundException error)
    {
        return Results.NotFound(error.Message);
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/sede/info", () => EstadoSede()); //Devuelve datos del JSON de la sede
app.MapPost("/api/prueba-mensaje/{sedeDestino}", async (string sedeDestino) => //prueba para el rabbit
{
    await rabbit.SolicitarPedidoAsync("PRUEBA", id, sedeDestino);
    return Results.Accepted();
});

app.MapPost("/api/pedidos/{pedidoId}/entregar", async (string pedidoId) =>
{
    // Busca el pedido solicitado en el historial de esta sede.
    Pedido? pedido = null;
    foreach (Pedido existente in pedidos)
    {
        if (existente.Id == pedidoId)
        {
            pedido = existente;
            break;
        }
    }
    if (pedido is null)
        return Results.NotFound("No existe ese pedido.");
    if (pedido.Estado != "Pendiente")
        return Results.Conflict("El pedido no está Pendiente.");
    // Comprueba la ruta sin mover el vehículo ni descontar stock.
    bool rutaDisponible = servicioRutas.EsDestinoAlcanzable(
        servicioRutas.UbicacionActualVehiculo,
        pedido.Destino);
    if (!rutaDisponible)
    {
        try
        {
            // Si el viaje no se puede hacer, libera las reservas en las sedes proveedoras.
            await OrderService.CancelarReservasDePedidoAsync(pedido, id, rabbit);
            pedido.MotivoRechazo = servicioRutas.ExplicarDestinoInalcanzable(
            servicioRutas.UbicacionActualVehiculo, pedido.Destino) ?? "No hay ruta alcanzable.";
            pedido.Estado = "Rechazado";
            PersistenceService.Guardar(Path.Combine(carpetaDatos, "Pedidos.json"), pedidos);
            return Results.BadRequest("No hay ruta alcanzable; se liberaron las reservas.");
        }
        catch (InvalidOperationException error)
        {
            return Results.Conflict(error.Message);
        }
        catch (TimeoutException error)
        {
            return Results.Conflict($"No se pudo confirmar la liberación de todas las reservas: {error.Message}");
        }
    }
    try
    {
        // Todas las sedes descuentan primero las cantidades que tenían reservadas.
        // Si un pedido se reintenta, las sedes responden de forma idempotente.
        await OrderService.ConfirmarReservasAsync(pedido, id, rabbit);
        // Ya confirmado el stock, mueve el vehículo por la ruta.
        int tiempoAntes = servicioRutas.TiempoAcumuladoMinutos;
        if (!servicioRutas.MoverA(pedido.Destino))
            return Results.Conflict("La ruta dejó de estar disponible después de confirmar el stock.");
        int tiempoTraslado = servicioRutas.TiempoAcumuladoMinutos - tiempoAntes;
        // Solo registra la venta después de confirmar el descuento en todas las sedes.
        var resultado = OrderService.RegistrarEntrega(pedidoId, pedidos, ventas, id, tiempoTraslado,
            Path.Combine(carpetaDatos, "Pedidos.json"),
            Path.Combine(carpetaDatos, "ventas.json"));
        pedidos = resultado.Pedidos;
        ventas = resultado.Ventas;
        return Results.Ok(resultado.VentaCreada);
    }
    catch (InvalidOperationException error)
    {
        return Results.Conflict(error.Message);
    }
    catch (TimeoutException error)
    {
        // El pedido sigue pendiente; al reintentar, las sedes que ya descontaron
        // reconocerán la confirmación repetida y no descontarán dos veces.
        return Results.Conflict(
            $"No se recibió confirmación de todas las sedes: {error.Message}");
    }
});

app.MapPost("/api/entregas/siguiente", async () =>
{
    // Obtiene solo pedidos pendientes y guarda el estado inicial del recorrido.
    Pedido[] pendientes = FiltrarPendientes(pedidos);
    string origen = servicioRutas.UbicacionActualVehiculo;
    int tiempoAntes = servicioRutas.TiempoAcumuladoMinutos;
    // Selecciona la siguiente visita y mueve el vehículo hasta su destino.
    Pedido[] entregados = servicioRutas.CalcularSiguienteEntrega(pendientes);
    if (entregados.Length == 0)
    {
        if (pendientes.Length > 0)
        {
            try
            {
                // Si ninguno de los pedidos puede alcanzarse, libera sus reservas.
                foreach (Pedido pendiente in pendientes)
                {
                    await OrderService.CancelarReservasDePedidoAsync(pendiente, id, rabbit);
                    pendiente.MotivoRechazo = "No hay ruta alcanzable desde la ubicación actual del vehículo.";
                    pendiente.Estado = "Rechazado";
                }
                PersistenceService.Guardar(Path.Combine(carpetaDatos, "Pedidos.json"), pedidos);
            }
            catch (InvalidOperationException error)
            {
                return Results.Conflict(error.Message);
            }
            catch (TimeoutException error)
            {
                return Results.Conflict($"No se confirmó la liberación de todas las reservas: {error.Message}");
            }
        }
        return Results.Ok(new
        {
            hayEntrega = false,
            mensaje = pendientes.Length == 0
                ? "No hay pedidos pendientes."
                : "No se encontró una ruta alcanzable; se cancelaron las reservas.",
            ubicacionActualVehiculo = origen,
            tiempoAcumuladoMin = tiempoAntes
        });
    }
    int tramo = servicioRutas.TiempoAcumuladoMinutos - tiempoAntes;
    string[] idsEntregados = new string[entregados.Length];
    try
    {
        // Confirma primero el stock de todos los pedidos de esta visita.
        // Si uno falla, todavía no se registran ventas para ninguno.
        foreach (Pedido pedido in entregados)
        {
            await OrderService.ConfirmarReservasAsync(pedido, id, rabbit);
        }
        // Una vez confirmados todos los descuentos, registra las ventas.
        for (int i = 0; i < entregados.Length; i++)
        {
            var resultado = OrderService.RegistrarEntrega(entregados[i].Id, pedidos, ventas, id, tramo,
                Path.Combine(carpetaDatos, "Pedidos.json"),
                Path.Combine(carpetaDatos, "ventas.json"));
            pedidos = resultado.Pedidos;
            ventas = resultado.Ventas;
            idsEntregados[i] = entregados[i].Id;
        }
    }
    catch (InvalidOperationException error)
    {
        return Results.Conflict(error.Message);
    }
    catch (TimeoutException error)
    {
        // El pedido permanece pendiente. Si se reintenta, las confirmaciones
        // ya recibidas no deben descontar otra vez.
        return Results.Conflict($"No se recibió confirmación de todas las sedes: {error.Message}");
    }
    return Results.Ok(new
    {
        hayEntrega = true,
        origen,
        destino = servicioRutas.UbicacionActualVehiculo,
        tramoMin = tramo,
        tiempoAcumuladoMin = servicioRutas.TiempoAcumuladoMinutos,
        ubicacionActualVehiculo = servicioRutas.UbicacionActualVehiculo,
        pedidosEntregados = idsEntregados
    });
});

// Reinicia el vehículo en la sede para la salida de las 11 o las 15
IResult NuevaSalida(NuevaSalidaSolicitud? solicitud)
{
    if (solicitud is null)
        return Results.BadRequest("Indicá la hora de salida: { \"hora\": 11 } o { \"hora\": 15 }.");
    try
    {
        servicioRutas.IniciarNuevaSalida(solicitud.Hora);
    }
    catch (ArgumentException error)
    {
        return Results.BadRequest(error.Message);
    }
    return Results.Ok(EstadoSede());
}
app.MapPost("/api/entregas/nueva-salida", NuevaSalida);
app.MapPost("/api/entregas/nuevasalida", NuevaSalida);   // alias, ver nota abajo

app.Run();

static string ObtenerArgumento(string[] argumentos, string nombre) //Función auxiliar para ver errores  
{
    int posicion = Array.IndexOf(argumentos, nombre);
    if (posicion < 0 || posicion + 1 >= argumentos.Length)
    {
        throw new ArgumentException($"Falta el argumento {nombre}.");
    }
    return argumentos[posicion + 1];
}

static T[] Agregar<T>(T[] elementos, T elemento)
{
    var arreglo = new ArregloDinamico<T>();
    foreach (T existente in elementos)
        arreglo.Agregar(existente);
    arreglo.Agregar(elemento);
    return arreglo.AArreglo();
}

object EstadoSede() => new
{
    sede,
    id,
    puerto,
    nombre = ubicacionSede,                       // el nombre que usa el grafo
    ubicacionActualVehiculo = servicioRutas.UbicacionActualVehiculo,
    tiempoAcumuladoRecorrido = servicioRutas.TiempoAcumuladoMinutos,
    horaSalida = servicioRutas.HoraSalida
};

// Devuelve solo los pedidos en estado "Pendiente" (arreglos nativos, sin LINQ)
static Pedido[] FiltrarPendientes(Pedido[] todos)
{
    int cantidad = 0;
    foreach (Pedido p in todos)
        if (p.Estado == "Pendiente") cantidad++;
    Pedido[] resultado = new Pedido[cantidad];
    int k = 0;
    foreach (Pedido p in todos)
        if (p.Estado == "Pendiente") resultado[k++] = p;
    return resultado;
}

record NuevaSalidaSolicitud(int Hora);
record AgregarStockSolicitud(string Codigo, int CantidadAgregar, int Cantidad);
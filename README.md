# ConviTEC

Proyecto académico de gestión de pedidos para cuatro sedes. Incluye una API
ASP.NET Core, persistencia JSON local por sede, rutas calculadas con grafos y
Dijkstra, catálogo de stock global y coordinación de reservas entre sedes con
RabbitMQ.

## Requisitos

- Git
- .NET 10 SDK
- Docker con Docker Compose
- Acceso a un broker RabbitMQ compartido para ejecutar más de una sede

## Obtener y compilar el proyecto

Los comandos de esta guía se ejecutan desde la raíz del repositorio.

```bash
git clone <URL_DEL_REPOSITORIO>
cd ProyectoDatos2
git switch feature/paso4-rabbitmq
git pull origin feature/paso4-rabbitmq
dotnet restore ConviTEC/ConviTEC.csproj
dotnet build ConviTEC/ConviTEC.csproj
```

La rama `feature/paso4-rabbitmq` contiene la integración del backend de pedidos,
entregas y estadísticas. Si el equipo indica otra rama de trabajo, usa esa rama
en lugar de la del ejemplo.

## Configurar RabbitMQ

En la raíz del repositorio, crea un archivo local `.env`:

```dotenv
RABBITMQ_USER=convitec
RABBITMQ_PASSWORD=elige_una_clave_local
```

Usa una contraseña propia. No compartas ni subas `.env`; el archivo está
excluido por `.gitignore`.

Arranca el broker:

```bash
docker compose up -d
docker compose ps
```

RabbitMQ publica AMQP en el puerto `5672`. El panel administrativo está en
<http://localhost:15672> y solo se publica en la computadora anfitriona; inicia
sesión con las credenciales de `.env`.

Para detener el broker sin eliminar sus datos persistidos:

```bash
docker compose down
```

No uses `docker compose down -v` si quieres conservar el volumen del broker.
RabbitMQ puede conservar las credenciales de su volumen inicial; cambiar `.env`
no necesariamente cambia la contraseña de un volumen ya creado.

## Ejecutar una sede

La API requiere los argumentos `--sede`, `--id` y `--port`. En Bash, exporta
las variables de conexión en la misma terminal donde vas a iniciar cada API:

```bash
export RABBITMQ_HOST=localhost
export RABBITMQ_USER=convitec
export RABBITMQ_PASSWORD='elige_una_clave_local'
dotnet run --project ConviTEC/ConviTEC.csproj -- --sede LIB --id LIB --port 5001
```

Docker Compose lee `.env`, pero el proceso .NET no lo carga automáticamente;
por eso hay que exportar las variables para la API. Si abres otra terminal,
vuelve a exportarlas allí.

IDs de sede admitidos:

| ID | Sede |
|---|---|
| `LIB` | Liberia |
| `ALA` | Alajuela |
| `SJ` o `SAN` | San José |
| `LIM` | Limón |

Para iniciar otra sede en la misma computadora, abre otra terminal, exporta las
variables y usa un ID y puerto distintos:

```bash
export RABBITMQ_HOST=localhost
export RABBITMQ_USER=convitec
export RABBITMQ_PASSWORD='elige_una_clave_local'
dotnet run --project ConviTEC/ConviTEC.csproj -- --sede ALA --id ALA --port 5002
```

La API escucha actualmente en `http://localhost:<puerto>`. Puedes comprobar
que inició con:

```bash
curl http://localhost:5001/api/sede/info
```

## Ejecutar sedes en varias computadoras

Una computadora hospeda RabbitMQ y cada computadora puede ejecutar una sede.

1. En la anfitriona, sigue la sección de configuración de RabbitMQ.
2. Averigua su IP privada y permite conexiones entrantes al puerto `5672` en el
   firewall.
3. En cada computadora que ejecute una sede, configura las mismas credenciales
   y apunta `RABBITMQ_HOST` a la IP o nombre de la anfitriona. Por ejemplo:

   ```bash
   export RABBITMQ_HOST=192.168.1.50
   export RABBITMQ_USER=convitec
   export RABBITMQ_PASSWORD='la_misma_clave_del_broker'
   ```

4. Inicia en cada computadora una sede distinta con su ID y puerto local.

No uses `localhost` como `RABBITMQ_HOST` en una computadora cliente: allí
`localhost` significa la propia computadora, no la anfitriona. La API sigue
escuchando solo en `localhost`, por lo que las interfaces/API de cada sede se
usan localmente en su computadora; la comunicación entre sedes ocurre por
RabbitMQ.

Cada sede conserva sus propios JSON en `ConviTEC/Data/<ID_SEDE>/` (`Inventario.json`,
`Reservas.json`, `Pedidos.json`, `ventas.json` y su propia copia aislada
`globalStock.json`, inicializada desde la semilla `ConviTEC/Data/globalStock.json` al
arrancar si aún no existe). Las actualizaciones de stock se difunden por RabbitMQ
fanout y cada instancia actualiza únicamente sus propios archivos locales.

Las sedes por defecto son `LIB`, `ALA`, `SJ` y `LIM`, pero la API también admite
cualquier sede definida en `ConviTEC/Data/rutas.json` pasándola en `--sede` y `--id`
(declarando sus colas en RabbitMQ dinámicamente).

## Flujo distribuido de pedidos

1. `POST /api/pedidos` valida los datos y comprueba que el destino sea
   alcanzable.
2. El catálogo global se usa para planificar qué sedes podrían aportar cada
   producto. No se considera autoridad final: cada sede proveedora verifica
   su inventario real.
3. La sede solicitante envía `RESERVAR_STOCK` a cada proveedora y espera una
   respuesta con timeout. Cada proveedora guarda su reserva temporal en
   `ConviTEC/Data/<ID_SEDE>/Reservas.json`.
4. Si todas aceptan, el pedido queda `Pendiente`. Si una rechaza o no responde,
   se intenta enviar `CANCELAR_RESERVA` a las sedes que ya aceptaron.
5. Al completar la ruta, se envía `CONFIRMAR_DESCUENTO` a las sedes
   participantes. Cada una descuenta de su inventario local, guarda el JSON y
   publica la nueva existencia en RabbitMQ.
6. Después de confirmar el stock, la sede que entrega registra la venta y
   cambia el pedido a `Entregado`.

Una reserva activa reduce las unidades disponibles para otros pedidos, pero no
descuenta físicamente el inventario hasta la confirmación. Las confirmaciones
repetidas son idempotentes para evitar descontar dos veces si se reintenta una
solicitud.

## Endpoints disponibles

Los ejemplos suponen que la sede `LIB` corre en el puerto `5001`.

| Método | Ruta | Función |
|---|---|---|
| `GET` | `/` | Sirve la interfaz web (`ConviTEC/wwwroot/index.html`). |
| `GET` | `/api/sede/info` | Devuelve la sede, su ID, puerto y estado del vehículo. |
| `GET` | `/api/catalogo/global` | Consulta el catálogo global (precios, categorías y stock conocido por sede). |
| `GET` | `/api/inventario/local` | Consulta los productos locales desde el Árbol AVL (`ArbolInOrder`, con precios y cantidades). |
| `POST` | `/api/inventario/agregar` | Incorpora nuevas unidades al inventario local, actualiza el Árbol AVL y difunde el cambio por RabbitMQ. |
| `POST` | `/api/inventario/local` | Establece una cantidad exacta para un producto local existente y difunde el cambio. |
| `POST` | `/api/pedidos` | Valida el pedido, solicita reservas a las sedes necesarias y lo registra como pendiente o rechazado. |
| `GET` | `/api/pedidos/historial` | Consulta el historial de pedidos de la sede. |
| `GET` | `/api/pedidos/pendientes` | Consulta pedidos pendientes. |
| `POST` | `/api/pedidos/{pedidoId}/entregar` | Comprueba la ruta, confirma reservas y registra la venta del pedido. |
| `POST` | `/api/entregas/siguiente` | Hace la siguiente visita y entrega los pedidos pendientes de ese destino. |
| `POST` | `/api/entregas/nueva-salida` | Reinicia el vehículo para una salida a las 11 o a las 15. |
| `GET` | `/api/ventas` | Consulta ventas de la sede. |
| `GET` | `/api/ventas/estadisticas` | Consulta las estadísticas calculadas de ventas. |
| `POST` | `/api/ventas` | Registra una venta enviada manualmente si su ID no está repetido. |
| `POST` | `/api/prueba-mensaje/{sedeDestino}` | Envía un mensaje directo de prueba a otra sede. |

La ruta `/api/entregas/nuevasalida` también está registrada como alias de
`/api/entregas/nueva-salida`.

## Ejemplo: crear y entregar un pedido entre sedes

En los datos semilla, `AA08` tiene stock en Alajuela. Inicia RabbitMQ y las
APIs de `LIB` y `ALA`; el pedido de ejemplo sale de Liberia y llega a Cañas.

Primero consulta el catálogo y el inventario para confirmar el estado de los
datos:

```bash
curl http://localhost:5001/api/catalogo/global
curl http://localhost:5001/api/inventario/local
```

Crea el pedido:

```bash
curl -X POST http://localhost:5001/api/pedidos \
  -H 'Content-Type: application/json' \
  -d '{"destino":"Cañas","detalles":[{"codigoProducto":"AA08","cantidad":1,"precioUnitario":700}]}'
```

La respuesta contiene el ID del pedido. Úsalo para completar la entrega:

```bash
curl -X POST http://localhost:5001/api/pedidos/ID_DEL_PEDIDO/entregar
```

Verifica el pedido, las existencias y la venta:

```bash
curl http://localhost:5001/api/pedidos/historial
curl http://localhost:5001/api/inventario/local
curl http://localhost:5001/api/ventas
curl http://localhost:5001/api/catalogo/global
```

Para probar stock insuficiente, solicita más unidades de las que aparecen en el
catálogo y en el inventario de las sedes. La sede proveedora vuelve a validar
su stock y puede rechazar la reserva aunque el catálogo global esté atrasado.

## Persistencia y datos de prueba

- Inventario: `ConviTEC/Data/<ID_SEDE>/Inventario.json`
- Reservas: `ConviTEC/Data/<ID_SEDE>/Reservas.json`
- Pedidos: `ConviTEC/Data/<ID_SEDE>/Pedidos.json`
- Ventas: `ConviTEC/Data/<ID_SEDE>/ventas.json`
- Catálogo global local de la sede: `ConviTEC/Data/<ID_SEDE>/globalStock.json` (semilla en `ConviTEC/Data/globalStock.json`)
- Rutas del grafo: `ConviTEC/Data/rutas.json`

La API modifica estos archivos durante las pruebas. Usa una copia desechable
del proyecto o respalda los JSON antes de probar entregas; no ejecutes casos de
prueba directamente sobre datos que quieras conservar.

El inventario local conserva los campos del catálogo (`codigo`, `nombre`,
`descripcion`, `categoria`, `precio`, `cantidadLocal`). El servicio de reservas
actualiza `cantidadLocal` sin reemplazar los demás datos del producto.

## Funcionalidades y alcance actual

- API minimal ASP.NET Core con selección de sede por argumentos.
- Persistencia local en JSON para productos, reservas, pedidos y ventas.
- Catálogo global local que recibe actualizaciones fanout.
- Reservas distribuidas por RabbitMQ, con respuestas, timeout y cancelación de
  las reservas que ya habían sido aceptadas cuando otra sede falla.
- Confirmación del descuento al completar la entrega y registro de la venta.
- Exchanges RabbitMQ: `direct` para mensajes dirigidos a sedes y `fanout` para
  difundir actualizaciones de inventario.
- Cálculo de rutas y tiempos con grafo y Dijkstra; visitas que agrupan pedidos
  pendientes con el mismo destino.
- Estadísticas de venta a través de `StatsService` y `OrdenamientoPropio` (MergeSort propio y Producto Estrella).
- Catálogo local indexado en `ArbolAVL` reconstruido desde JSON al iniciar cada sede.
- Interfaz web en `ConviTEC/wwwroot` conectada a los endpoints REST de la API.

**Límites conocidos:** cada sede conserva sus datos en archivos locales; no
hay una base de datos central ni un mecanismo de recuperación transaccional
entre varios archivos y sedes. Si una confirmación falla después de que otra
sede ya descontó su stock, el pedido puede quedar pendiente; reintentar la
entrega vuelve a solicitar confirmación y las sedes ya confirmadas no vuelven
a descontar.

## Diagrama UML de Clases

```mermaid
classDiagram
    class Program {
        +GET /api/catalogo/global
        +GET /api/inventario/local
        +POST /api/inventario/agregar
        +POST /api/pedidos
        +POST /api/pedidos/{id}/entregar
        +POST /api/entregas/siguiente
        +GET /api/ventas/estadisticas
    }

    class Producto {
        +string Codigo
        +string Nombre
        +string Descripcion
        +string Categoria
        +double Precio
        +int CantidadLocal
        +ExistenciaSede[] StockGlobal
    }

    class ExistenciaSede {
        +string IdSede
        +string Producto
        +int Cantidad
    }

    class GlobalStockProducto {
        +string Codigo
        +string Nombre
        +string Descripcion
        +string Categoria
        +decimal Precio
        +GlobalStockSede[] StockGlobal
    }

    class NodoAVL {
        +Producto producto
        +NodoAVL left
        +NodoAVL right
        +int altura
    }

    class ArbolAVL {
        -NodoAVL raiz
        +Insertar(Producto valor) void
        +Buscar(string codigo) Producto
        +Eliminar(string codigo) bool
        +ArbolInOrder() Producto[]
    }

    class InventoryService {
        -ArbolAVL arbolInventarioLocal
        -Producto[] catalogoGlobal
        +ObtenerCatalogoLocal() Producto[]
        +ObtenerCatalogoGlobal() Producto[]
        +BuscarProductoLocal(string codigo) Producto
        +AgregarStockLocal(string codigo, int cantidad) ExistenciaSede
        +ActualizarStockExactoLocal(string codigo, int cantidad) ExistenciaSede
        +ReservarStockTemporal(string codigo, int cantidad) bool
        +ConfirmarReserva(string codigo, int cantidad) ExistenciaSede
        +LiberarReserva(string codigo, int cantidad) void
        +AplicarActualizacionGlobal(ExistenciaSede existencia) void
    }

    class ArregloDinamico~T~ {
        -T[] elementos
        -int cantidad
        +Agregar(T elemento) void
        +AArreglo() T[]
    }

    class ColaPropia~T~ {
        -T[] elementos
        -int cantidad
        +Encolar(T elemento) void
        +Desencolar() T
        +AArreglo() T[]
    }

    class Graph {
        -string[] names
        -int[,] matrix
        -int count
        +LoadFromJson(string path) Graph
        +AddVertex(string name) int
        +AddEdge(string a, string b, int minutes) void
        +IndexOf(string name) int
    }

    class Dijkstra {
        +Run(Graph g, int source, out int[] dist, out int[] prev) void
        +GetPath(Graph g, int[] dist, int[] prev, int target) string[]
    }

    class Pedido {
        +string Id
        +DateTime FechaCreacion
        +string Estado
        +string SedeOrigen
        +string Destino
        +string MotivoRechazo
        +DetallePedido[] Detalles
        +string[] SedesParticipantes
    }

    class DetallePedido {
        +string CodigoProducto
        +int Cantidad
        +decimal PrecioUnitario
    }

    class Venta {
        +string Id
        +string PedidoId
        +string SedeId
        +DateTime Fecha
        +DetallePedido[] Detalles
        +decimal MontoTotal
        +int TiempoTrasladoMinutos
        +decimal Rendimiento
    }

    class ReservaTemporal {
        +string PedidoId
        +DetallePedido[] Detalles
        +string Estado
    }

    class MensajeRabbit {
        +string Tipo
        +string PedidoId
        +string SolicitudId
        +string SedeOrigen
        +string SedeDestino
        +string ReplyTo
        +string CorrelationId
        +DetallePedido[] Detalles
        +bool? Aceptada
        +string MensajeRespuesta
    }

    class OrdenamientoPropio {
        +MergeSortPorRendimiento(PedidoRendimiento[] pedidos) void
        +CalcularProductoEstrella(Venta[] ventas) ProductoEstrellaResultado
        +CalcularMontoPedido(Pedido pedido) decimal
    }

    class InventoryReservationService {
        -InventoryService servicioInventario
        -ReservaTemporal[] reservas
        -string sedeId
        +ObtenerProductosLocales() Producto[]
        +ObtenerInventario() ExistenciaSede[]
        +AgregarStockAsync(string codigo, int cantidad) Task~ExistenciaSede~
        +ActualizarExistenciaAsync(ExistenciaSede existencia) Task~ExistenciaSede~
        +ProcesarSolicitudAsync(MensajeRabbit solicitud) Task~MensajeRabbit~
    }

    class GlobalStockService {
        -GlobalStockProducto[] productos
        +ObtenerProductos() GlobalStockProducto[]
        +BuscarProducto(string codigo) GlobalStockProducto
        +Actualizar(ExistenciaSede existencia) void
    }

    class RoutingService {
        -Graph grafo
        +string UbicacionActualVehiculo
        +int TiempoAcumuladoMinutos
        +int HoraSalida
        +EsDestinoAlcanzable(string origen, string destino) bool
        +CalcularSiguienteEntrega(Pedido[] pendientes) Pedido[]
        +IniciarNuevaSalida(int hora) void
    }

    class OrderService {
        +CrearPedidoDistribuidoAsync(...) Task~Pedido[]~
        +ConfirmarReservasAsync(...) Task
        +CancelarReservasDePedidoAsync(...) Task
        +RegistrarEntrega(...) ResultadoEntrega
    }

    class StatsService {
        +ObtenerPeoresPedidos(PedidoRendimiento[] pedidos) PedidoRendimiento[]
        +ObtenerProductoEstrella(Venta[] ventas) ProductoEstrellaResultado
        +ObtenerResumen(Venta[] ventas, PedidoRendimiento[] pedidos) ResumenEstadisticas
    }

    class RabbitMqService {
        +IniciarAsync(string sedeActualId) Task
        +SolicitarRespuestaAsync(MensajeRabbit solicitud, TimeSpan timeout) Task~MensajeRabbit~
        +ResponderAsync(MensajeRabbit solicitud, MensajeRabbit respuesta) Task
        +PublicarActualizacionInventarioAsync(ExistenciaSede existencia) Task
        +EscucharAsync(string sedeId, Func handler) Task
        +EscucharActualizacionesInventarioAsync(...) Task
    }

    class PersistenceService {
        +Cargar~T~(string ruta) T[]
        +Guardar~T~(string ruta, T[] datos) void
    }

    class ResumenEstadisticas {
        +Venta[] HistorialVentas
        +ProductoEstrellaResultado ProductoEstrella
        +PedidoRendimiento[] PeoresPedidos
    }

    class PedidoRendimiento {
        +string IdPedido
        +string Destino
        +decimal MontoTotal
        +int TiempoTrasladoMinutos
        +CalcularRendimiento() decimal
    }

    class ProductoEstrellaResultado {
        +string CodigoProducto
        +string NombreProducto
        +decimal IngresoTotal
    }

    Program --> InventoryService
    Program --> InventoryReservationService
    Program --> GlobalStockService
    Program --> OrderService
    Program --> RabbitMqService
    Program --> RoutingService
    Program --> StatsService

    ArbolAVL *-- NodoAVL
    NodoAVL --> Producto
    Pedido *-- DetallePedido
    Venta *-- DetallePedido
    ReservaTemporal *-- DetallePedido
    MensajeRabbit *-- DetallePedido
    InventoryService *-- ArbolAVL
    InventoryService ..> PersistenceService : carga y guarda JSON
    InventoryService ..> ExistenciaSede : representa stock
    InventoryReservationService --> InventoryService : delega stock local
    InventoryReservationService --> ReservaTemporal
    InventoryReservationService ..> PersistenceService
    GlobalStockService --> GlobalStockProducto
    GlobalStockProducto *-- GlobalStockSede
    RoutingService --> Graph
    RoutingService ..> Dijkstra
    RoutingService ..> Pedido
    OrderService ..> RabbitMqService
    OrderService ..> GlobalStockService
    OrderService ..> PersistenceService
    RabbitMqService ..> MensajeRabbit
    RabbitMqService ..> ExistenciaSede
    Pedido *-- DetallePedido
    Pedido --> Venta
    Venta *-- DetallePedido
    ReservaTemporal *-- DetallePedido
    MensajeRabbit *-- DetallePedido
    StatsService ..> OrdenamientoPropio
    StatsService ..> Venta
    StatsService ..> PedidoRendimiento
    StatsService ..> ResumenEstadisticas
    OrdenamientoPropio ..> PedidoRendimiento
    OrdenamientoPropio ..> ProductoEstrellaResultado
```

## Capturas de la Interfaz Web

### Catálogo Global (4 Sedes)
![Catálogo Global](docs/capturas/01-catalogo-global.png)

### Entregas y Pedidos (Dijkstra y Salidas 11:00 a.m. / 3:00 p.m.)
![Entregas y Pedidos](docs/capturas/02-entregas-pedidos.png)

### Ventas y Estadísticas (Producto Estrella y Peores Pedidos)
![Ventas y Estadísticas](docs/capturas/03-ventas-estadisticas.png)

## Documento de Diseño (Atributo DI1–DI4)

El análisis completo de necesidades, alternativas diferenciables, selección, diseño detallado y validación (DI1–DI4) se encuentra en [`DOCUMENTO_DISENO.md`](DOCUMENTO_DISENO.md).

## Solución de problemas

- Si faltan `RABBITMQ_USER` o `RABBITMQ_PASSWORD`, expórtalas en la terminal de
  la API; crear `.env` solo configura Docker Compose.
- Si una sede no conecta con RabbitMQ, revisa `docker compose ps`, el estado
  del broker, el puerto `5672`, el firewall y el valor de `RABBITMQ_HOST`.
- Si `POST /api/pedidos` devuelve rechazado, revisa el destino en
  `ConviTEC/Data/rutas.json`, el catálogo global y el inventario real de las
  sedes proveedoras.
- Si el endpoint devuelve conflicto por reserva, revisa
  `ConviTEC/Data/<ID_SEDE>/Reservas.json` y la consola de las APIs participantes.
- Los destinos deben coincidir con los nombres del grafo; por ejemplo,
  `Cañas`, `Heredia`, `San José` y `Limón`.

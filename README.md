# Proyecto 2 De Algoritmos y Estructuras de Datos I : ConviTEC | Rama: `feature/paso3-logica-local`

## ConviTEC -> Algorithms ->
### **Dijkstra.cs:**
El archivo con la clase `Dijkstra`, que tiene toda la informacion y funcionalidades para encontrar la ruta mas cercana como el algoritmo estipula. Si no tiene una ruta, es inalcanzable, considerado como `Infinity`, y se llama por medio de:
`Dijkstra.Run(Graph g, int source, out int[] dist, out int[] prev)`.
Los out daran unas variables ya listas con: 
- Los minutos minimos desde `source` hasta el lugar `i` (`dist[i]`) al final de la ejecucion de la funcion
- Desde que lugar se viene para llegar a `i` (`prev[i]`)

Tambien tiene `Dijkstra.GetPath(Graph g, int[] dist, int[] prev, int target)`, que reconstruye el camino hasta `target` con ayuda de `prev` y lo devuelve como un `string[]` (de origen a destino, con los puntos intermedios incluidos). Si `target` es inalcanzable o no existe, devuelve un array vacio.

## ConviTEC ->
### Web Builder (ahora todo el proyecto del grupo esta dentro de esta carpeta, con un solo `.csproj`), aunque hay cosas que si se utilizan y soy capaz de explicar, por ahora:

## ConviTEC -> Models ->
### **DetallesPedido.cs**
Guarda los detalles de un pedido, como el `CodigoProducto`, `Cantidad`, `PrecioUnitario`, todos son getters y setters

### **Pedidos.cs**
Tiene la clase `Pedido`, con puros getters y setters. Ahorita se usa mas que todo el `Id`, `Destino`, `Estado` y `DetallePedido[] Detalles`
- `Id` guarda la ID unica del `Pedido`
- `Estado` guarda si esta `Pendiente`, `Rechazado` o `Entregado`
- `Destino` guarda el nombre del destino al que quiere llegar
- `Detalles` guarda los detalles del pedido en un array de `DetallePedido[]`

### **ExistenciaSede.cs:**
Un `namespace` que representa la existencia de un producto en una sede

### **Producto.cs:**
Un `namespace` que representa un producto del catalogo

### **RutaGrafo.cs:**
Una clase meramente usada como modelo de datos. Representa una fila de la tabla de rutas del enunciado como `string id, string origen, string destino, int tiempo` (por ejemplo `R08, San José, Cartago, 45`) y no tiene logica, solo guarda esos datos.

### Los demas (`Venta.cs` y `MensajeRabbit.cs`) aun no los utilizo (yo *Evan*), asi que espero una explicacion de *Fabricio*

## ConviTEC -> Data ->
### **rutas.json:**
Informacion de todas las rutas disponibles dadas por el profe, en un listado `.json` mas facil de acceder. Se lee usando el `ContentRootPath` (igual que las carpetas de cada sede), porque el proyecto web no copia los `.json` a la carpeta `bin`.

### El resto de la carpeta
La carpeta `SeedsJSON` ya no existe, ahora los catalogos y el `globalStock.json` estan aqui, junto con una carpeta por sede (`ALA`, `LIB`, `LIM`, `SAN`) que tiene su `Inventario.json`, `Pedidos.json` y `ventas.json`.

## ConviTEC -> Services ->
### **RoutingService.cs**
Toma un `Graph grafo` y un `string sede`, si no existe dice que no existe y termina. Si existe: pone la `UbicacionActualVehiculo` en la sede, el `TiempoAcumuladoMinutos` en 0, asigna su `grafo` y su `sede`, y su `HoraSalida` a las 11:00 a.m.

Ahora tambien toma en cuenta `Pedido` de *Fabricio*, asi que tiene `CalcularSiguienteEntrega`, que, de la lista de pedidos, saca el mas cercano y entrega todo lo que haya pendiente ahi, retorna los `entregados` como un array de `Pedido[]`. No los quita de la lista de pendientes, eso lo hace quien lo llama (en este caso `Program.cs`)

Antes de hacer una salida, debe chequear que sea a las 11am o las 3pm, y luego cambia su `HoraSalida`, su `UbicacionActualVehiculo` en la sede y el `TiempoAcumuladoMinutos` de vuelta a 0

Para revisar si un `string destino` es alcanzable desde un `string origen`, hace `Dijkstra.Run(...)` y si da `Infinity`, da `false`, si no, da `true`

Para `MoverA(...)` un lugar dado por `string destino`, el vehiculo debe sumar ese tiempo, ir a la nueva ubicacion y devolver `true` o devolver `false` si no pudo

### Los demas servicios
De `OrderService.cs` yo solo uso `RegistrarEntrega` (en el endpoint de entregas). `PersistenceService.cs`, `RabbitMQServices.cs` y `StatsService.cs` aun no los utilizo (yo *Evan*), asi que espero una explicacion de *Fabricio* y *Gabriel*

## ConviTEC -> Structures ->
### **ArbolAVL.cs:**
El archivo encargado de la realizacion de un ArbolAVL para organizacion de productos. Tiene opciones para insercion, rotaciones `RR, LL, RL, LR`, da el `balance` de los nodos y la `altura`. Antes no compilaba bien y el `.csproj` lo ignoraba, pero con el `.csproj` unificado ya no se ignora

### **Graph.cs:**
El archivo con la clase `Graph` estructural para la creacion de los grafos utilizados en el proyecto. Tiene dos diferentes constructores:
- `Graph LoadFromJson(string path)`
- `Graph(int capacity = 2)`

Los grafos tienen varios metodos, como:
- `AddVertex(string name)`: Retorna el indice del vertice, si ya existia o lo crea y retorna su indice asignado
- `AddEdge(string a, string b, int minutes)`: Crea un camino entre dos vertices, con peso minutes, utiliza `AddVertex` para añadirlos en caso de que no existan y que no reviente, modifica la matriz del grafo para tomar en cuenta el nuevo tiempo entre esos dos vertices
- `resize()`: Se llama automaticamente si se llega a la capacidad maxima del grafo, crea una nueva lista y una nueva matriz del doble del tamaño para guardar todos los datos viejos ahi y los nuevos datos que entren

### Las demas estructuras
`ArregloDinamico.cs`, `ColaPropia.cs` y `OrdenamientoPropio.cs` no son mias, asi que espero una explicacion de *Fabricio* y *Gabriel*

## ConviTEC -> wwwroot ->
### Base para la Pagina Web
Ahorita `app.js` tiene `USE_MOCK = false`, pero los `fetch` de `/api/entregas/siguiente` y `/api/entregas/nueva-salida` todavia estan como `TODO`, esos los conecta *Gabriel*

## ConviTEC -> **Program.cs:**
Ya no es mi archivo de pruebas, ahora es el `Program.cs` del Web API de *Fabricio* (el unico del proyecto) y ahi se conecta lo mio. Lo que toca al grafo y las rutas es:
- Carga el grafo con `Graph.LoadFromJson(...)`, y la ruta del `rutas.json` sale del `ContentRootPath`
- Crea el `RoutingService` (`servicioRutas`) segun el `--id` de la sede: `LIB` es Liberia, `ALA` es Alajuela, `SJ` o `SAN` es San José y `LIM` es Limón
- `POST /api/pedidos`: le pasa a `OrderService.CrearPedido` el chequeo `servicioRutas.EsDestinoAlcanzable(...)` para rechazar los pedidos a destinos inalcanzables
- `GET /api/sede/info`: devuelve la info de la sede, incluyendo `nombre`, `ubicacionActualVehiculo`, `tiempoAcumuladoRecorrido` y `horaSalida` (es lo que lee `app.js`)
- `POST /api/entregas/siguiente`: saca los pedidos `Pendiente` con `FiltrarPendientes`, llama a `CalcularSiguienteEntrega` y, por cada pedido entregado, llama a `OrderService.RegistrarEntrega` usando el tiempo del tramo como tiempo de traslado. Responde con `hayEntrega`, `origen`, `destino`, `tramoMin`, `tiempoAcumuladoMin`, `ubicacionActualVehiculo` y `pedidosEntregados`. Si no hay nada que entregar (no hay pendientes o ninguno es alcanzable) da `hayEntrega = false` con un mensaje
- `POST /api/entregas/nueva-salida` (tambien funciona como `/api/entregas/nuevasalida`, hasta que se decida cual dejar): recibe `{ "hora": 11 }` o `{ "hora": 15 }` en el body y llama a `IniciarNuevaSalida`. Con otra hora da error `400`

Tiene tambien unas funciones auxiliares que son mias: `EstadoSede()` (arma lo que devuelve `sede/info`), `FiltrarPendientes(...)` (saca los `Pendiente` en un array nuevo, sin LINQ) y el `record NuevaSalidaSolicitud` (para leer la hora del body). `MoverA` tambien lo usa el `/api/pedidos/{pedidoId}/entregar` de *Fabricio*

## ConviTEC -> **ConviTEC.csproj:**
El unico `.csproj` del proyecto, el del Web API (`Microsoft.NET.Sdk.Web`, con el paquete `RabbitMQ.Client`). `ConviTEC.Graphs.csproj` ya no existe, ni la carpeta `Programa`, y como ahora todo esta dentro de la carpeta `ConviTEC` ya no hace falta ignorar carpetas ni incluir los `Models` a mano.

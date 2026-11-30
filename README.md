# ConviTEC

Proyecto de gestión local de pedidos e inventario para las sedes de ConviTEC.
Incluye una API ASP.NET Core, persistencia en archivos JSON, cálculo de rutas
con grafos y Dijkstra, y comunicación entre sedes mediante RabbitMQ.

## Requisitos

- Git
- .NET 10 SDK
- Docker con Docker Compose

## Ejecutar el proyecto

Los comandos siguientes se ejecutan desde la carpeta raíz del repositorio.

### 1. Obtener el código

```bash
git clone <URL_DEL_REPOSITORIO>
cd ProyectoDatos2
```

Si ya tiene el repositorio, entre a su carpeta y actualice la rama:

```bash
git switch develop
git pull origin develop
```

### 2. Configurar y arrancar RabbitMQ

El archivo `compose.yaml` obtiene usuario y contraseña de un archivo `.env` en
la raíz del repositorio. Cree ese archivo localmente:

```dotenv
RABBITMQ_USER=convitec
RABBITMQ_PASSWORD=cambie_esta_clave_local
```

Use una contraseña propia para el entorno local y no comparta ni suba `.env` al
repositorio. El archivo está excluido por `.gitignore`.

Arranque RabbitMQ:

```bash
docker compose up -d
docker compose ps
```

El contenedor publica AMQP en `localhost:5672` y la consola de administración
solo en el equipo local, en <http://localhost:15672>. Inicie sesión con el
usuario y la contraseña definidos en `.env`.

Para detener RabbitMQ sin borrar sus datos:

```bash
docker compose down
```

No agregue `-v` si desea conservar los datos persistidos del broker.

### 3. Restaurar y compilar

```bash
dotnet restore ConviTEC/ConviTEC.csproj
dotnet build ConviTEC/ConviTEC.csproj
```

### 4. Iniciar una sede

La API requiere los argumentos `--sede`, `--id` y `--port`, además de las
variables de entorno de RabbitMQ. En Bash, configure las mismas credenciales
que escribió en `.env` y ejecute la sede:

```bash
export RABBITMQ_HOST=localhost
export RABBITMQ_USER=convitec
export RABBITMQ_PASSWORD='cambie_esta_clave_local'
dotnet run --project ConviTEC/ConviTEC.csproj -- --sede LIB --id LIB --port 5001
```

`docker compose` lee `.env`, pero la aplicación .NET no lo carga por sí sola;
por eso se exportan las variables en la terminal que ejecuta la API. Si se
cierra esa terminal o se abre otra para ejecutar otra sede, vuelva a
configurarlas en esa terminal.

Identificadores de sede soportados: `LIB` (Liberia), `ALA` (Alajuela), `SJ` o
`SAN` (San José), y `LIM` (Limón). Para ejecutar varias sedes, abra una terminal
por sede, repita las exportaciones y use un puerto distinto, por ejemplo:

```bash
dotnet run --project ConviTEC/ConviTEC.csproj -- --sede ALA --id ALA --port 5002
```

La API escucha en `http://localhost:<puerto>`. La página estática se sirve en
la raíz. Puede comprobar que la sede inició correctamente con:

```bash
curl http://localhost:5001/api/sede/info
```

### 5. Probar los endpoints

Los ejemplos usan Liberia en el puerto `5001`. En el JSON de inventario actual
de `LIB` no hay existencias; agregue una existencia antes de crear un pedido
válido:

```bash
curl -X POST http://localhost:5001/api/inventario/local \
  -H 'Content-Type: application/json' \
  -d '{"idSede":"LIB","producto":"P001","cantidad":10}'
```

Crear un pedido. El destino debe ser alcanzable desde la sede según
`Data/rutas.json` y debe haber suficiente inventario:

```bash
curl -X POST http://localhost:5001/api/pedidos \
  -H 'Content-Type: application/json' \
  -d '{"destino":"Cañas","detalles":[{"codigoProducto":"P001","cantidad":2,"precioUnitario":1500}]}'
```

La respuesta contiene el ID asignado al pedido. Úselo para registrar la
entrega y generar la venta:

```bash
curl -X POST http://localhost:5001/api/pedidos/ID_DEL_PEDIDO/entregar
```

Consultar inventario y ventas:

```bash
curl http://localhost:5001/api/inventario/local
curl http://localhost:5001/api/ventas
```

Probar un mensaje dirigido a otra sede (el identificador de destino debe ser
`LIB`, `ALA`, `SJ` o `LIM`):

```bash
curl -X POST http://localhost:5001/api/prueba-mensaje/ALA
```

El mensaje y las actualizaciones de inventario recibidas se muestran en la
consola de la API.

### Ejecutar sedes en varias computadoras

Cada computadora puede ejecutar una sede y conectarse al mismo broker RabbitMQ.
Elija una computadora para hospedar RabbitMQ; las demás necesitan acceso de red
a esa computadora.

1. En la computadora anfitriona, siga los pasos de configuración de `.env` y
   arranque el broker con `docker compose up -d`.
2. Averigüe la dirección IP privada de esa computadora en la red local y
   permita conexiones entrantes al puerto `5672` en su firewall. Comparta la
   dirección solo con los equipos que deben conectarse. El panel de
   administración en `15672` permanece limitado al equipo anfitrión.
3. En cada computadora que ejecute una sede, configure las mismas credenciales
   que usa RabbitMQ y establezca `RABBITMQ_HOST` con la IP o el nombre del
   equipo anfitrión. Por ejemplo, si el broker está en `192.168.1.50`:

   ```bash
   export RABBITMQ_HOST=192.168.1.50
   export RABBITMQ_USER=convitec
   export RABBITMQ_PASSWORD='la_misma_clave_configurada_en_el_broker'
   ```

4. Inicie una sede distinta en cada equipo, usando sus identificadores
   (`LIB`, `ALA`, `SJ` o `LIM`) y el puerto local que corresponda:

   ```bash
   dotnet run --project ConviTEC/ConviTEC.csproj -- --sede ALA --id ALA --port 5002
   ```

   No use `localhost` como `RABBITMQ_HOST` en las computadoras cliente:
   `localhost` siempre se refiere a la propia computadora. El puerto de la API
   se usa localmente en cada equipo; actualmente la API escucha solo en
   `localhost`, por lo que otros equipos no pueden llamar directamente a sus
   endpoints.

Esta configuración habilita la conexión al broker compartido, pero no equivale
a una coordinación completa de pedidos entre sedes. Actualmente, los mensajes
recibidos se muestran en la consola y las actualizaciones difundidas no
modifican automáticamente el inventario de las otras sedes. Además, cada sede
guarda sus pedidos, ventas e inventario en archivos locales de su propia
computadora.

### Endpoints disponibles en esta rama

| Método | Ruta | Función |
|---|---|---|
| `GET` | `/` | Confirma que la API está funcionando. |
| `GET` | `/api/sede/info` | Devuelve nombre, identificador y puerto de la sede activa. |
| `GET` | `/api/inventario/local` | Consulta el inventario de la sede activa. |
| `POST` | `/api/inventario/local` | Agrega o actualiza una existencia local, persiste el JSON y publica una actualización global en RabbitMQ. |
| `POST` | `/api/pedidos` | Valida y registra un pedido como pendiente o rechazado, según sus datos, la ruta y el stock local. |
| `POST` | `/api/pedidos/{pedidoId}/entregar` | Mueve el vehículo por la ruta, marca el pedido entregado y registra una venta con tiempo de traslado. |
| `GET` | `/api/ventas` | Consulta las ventas registradas en la sede activa. |
| `POST` | `/api/ventas` | Registra una venta enviada por el cliente, si su ID no está repetido. |
| `POST` | `/api/prueba-mensaje/{sedeDestino}` | Envía un mensaje de prueba a la cola de la sede indicada. |

### Funcionalidades implementadas

- API web ASP.NET Core con selección de sede por argumentos de línea de comando.
- Inventario, pedidos y ventas independientes por sede, guardados como archivos
  JSON bajo `ConviTEC/Data/<ID_SEDE>/`.
- Validación de pedidos: productos, cantidades, precios, destino alcanzable y
  existencias locales suficientes.
- Cálculo de rutas y tiempos con un grafo cargado desde `Data/rutas.json` y el
  algoritmo de Dijkstra.
- Registro de la entrega y creación de una venta relacionada, incluyendo
  monto total y tiempo de traslado.
- Servicio de estadísticas de ventas (`StatsService`); todavía no está
  conectado a una ruta HTTP en esta rama.
- RabbitMQ con un exchange directo para mensajes entre sedes y un exchange
  `fanout` para difundir actualizaciones de inventario.
- Página estática básica servida desde `ConviTEC/wwwroot`.

**Alcance actual:** la validación del pedido consulta el stock local, pero no
lo reserva ni lo descuenta. Los consumidores RabbitMQ imprimen los mensajes y
actualizaciones recibidos; la coordinación de reservas entre sedes no está
implementada en este flujo.

La página incluye elementos visuales que todavía llaman a rutas no presentes
en la API de esta rama. Para probar las operaciones listadas arriba, use las
rutas API indicadas en la tabla.

## Datos y solución de problemas

- No borre los archivos de `ConviTEC/Data/<ID_SEDE>/` si desea conservar el
  historial local.
- Si la API indica que faltan `RABBITMQ_USER` o `RABBITMQ_PASSWORD`, exporte
  esas variables en la terminal desde la que inicia `dotnet run`.
- Si no puede conectar con RabbitMQ, compruebe `docker compose ps`, que el
  contenedor esté saludable y que `RABBITMQ_HOST=localhost`.
- Los nombres de destinos deben coincidir con los del grafo; por ejemplo,
  `San José`, `Alajuela`, `Cañas` y `Limón`.

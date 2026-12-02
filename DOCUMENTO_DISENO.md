# Documento de Diseño — Proyecto 2: ConviTEC

**Institución:** Instituto Tecnológico de Costa Rica (ITCR)  
**Escuela:** Escuela de Ingeniería en Computadores  
**Curso:** CE1103 Algoritmos y Estructuras de Datos 1  
**Proyecto:** ConviTEC — Inventario Distribuido y Sistema de Pedidos  
**Integrantes:** Gabriel, Jordanny, Evan y Fabricio  

---

## 1. DI1 — Identificación de Necesidades y Requerimientos

ConviTEC busca resolver la administración distribuida de inventarios, pedidos multi-sede y planificación de entregas para una cadena de tiendas de conveniencia con cuatro sedes en distintas provincias de Costa Rica (por defecto Liberia, Alajuela, San José y Limón, configurables). Cada sede opera de manera independiente sin base de datos central ni archivos compartidos, comunicándose únicamente por mensajería (RabbitMQ), manteniendo consistencia en reservas y optimizando rutas de entrega en dos salidas diarias (11:00 a.m. y 3:00 p.m.) sobre un grafo vial con un componente desconectado (Guanacaste).

### 1.1 Requerimientos Funcionales (RF)

| ID | Requerimiento Funcional | Descripción |
| :--- | :--- | :--- |
| **RF-01** | Gestión de inventario local jerárquico | Cada sede debe administrar su catálogo local (código, nombre, descripción, categoría, precio, cantidad) mediante una estructura jerárquica eficiente, permitiendo consultar existencias, incorporar nuevas unidades y descontar ventas/pedidos. |
| **RF-02** | Catálogo global sincronizado | Cada sede debe presentar una vista del catálogo global con la disponibilidad de cada producto en las distintas sedes, actualizada automáticamente por mensajes RabbitMQ cuando cualquier sede modifica su stock. |
| **RF-03** | Registro de pedidos multi-sede | El dependiente debe poder registrar pedidos con uno o varios productos, cantidades y destino, combinando existencias de distintas sedes cuando sea necesario y conservando las sedes participantes. |
| **RF-04** | Validación de ruta y reserva/rollback atómico | Antes de confirmar un pedido, se debe validar que exista ruta desde la sede receptora hasta el destino y solicitar reserva temporal a las sedes proveedoras; si falta stock o el destino es inalcanzable, se cancela el pedido completo con explicación y se liberan todas las reservas. |
| **RF-05** | Historial y pedidos pendientes | Cada sede debe almacenar y permitir consultar tanto el historial completo de pedidos (Pendientes, Entregados, Rechazados) como la lista actualizada de pedidos pendientes de entrega. |
| **RF-06** | Grafo vial y entregas paso a paso con Dijkstra | Cargar la red vial bidireccional ponderada (en minutos) desde `rutas.json` en una matriz de adyacencia; en cada salida (11:00 a.m. y 3:00 p.m.), calcular Dijkstra desde la ubicación actual, seleccionar el destino pendiente más cercano, consolidar todos los pedidos del mismo destino en una sola visita, actualizar ubicación, recalcular Dijkstra y acumular el tiempo total. |
| **RF-07** | Registro de ventas e historial | Al entregarse cada pedido, registrar la venta con productos, cantidades, precios unitarios, monto total, fecha, sede y tiempo de traslado, permitiendo consultar el historial por sede. |
| **RF-08** | Estadísticas de negocio | Calcular el **Producto Estrella** según mayores ingresos (`unidades * precio`) y ordenar los **Peores Pedidos** entregados de menor a mayor según `Rendimiento = Monto (₡) / Tiempo (min)` usando un algoritmo de ordenamiento propio. |

### 1.2 Requerimientos No Funcionales y Dimensiones del Atributo de Diseño (RNF)

| ID | Dimensión / Categoría | Descripción |
| :--- | :--- | :--- |
| **RNF-01** | Estructuras de datos y algoritmos propios | Prohibido usar colecciones nativas (`List<T>`, `Dictionary<K,V>`, `Queue<T>`, `Stack<T>`, `HashSet<T>`) o métodos nativos de ordenamiento/LINQ (`Sort()`, `OrderBy()`). Todas las estructuras (`ArbolAVL`, `Graph` en matriz de adyacencia, `ArregloDinamico<T>`, `ColaPropia<T>`) y algoritmos (`Dijkstra`, `MergeSort`) se implementan desde cero sobre arreglos nativos (`T[]`, `int[,]`) y nodos propios. |
| **RNF-02** | Arquitectura distribuida y persistencia aislada | Cuatro instancias independientes ejecutables en al menos 2 computadoras en red, comunicadas solo por RabbitMQ, sin bases de datos ni acceso directo a archivos de otra sede; cada sede persiste y reconstruye sus estructuras desde su propia carpeta `Data/{SedeId}/*.json`. |
| **RNF-03** | Manejo de casos borde y sedes dinámicas | Soportar colecciones vacías (sin caídas ni `NaN`), productos inexistentes, duplicados, destinos inalcanzables y sedes configurables en la defensa. |
| **RNF-04** | **Salud y seguridad pública** | Al planificar rutas de tiempo mínimo con Dijkstra y agrupar entregas en dos salidas programadas (11:00 a.m. y 3:00 p.m.) consolidando múltiples pedidos hacia un mismo destino en una sola visita, se reduce el tiempo de conducción en carretera de los repartidores, disminuyendo la fatiga laboral y el riesgo de accidentes viales. Además, validar rutas imposibles antes del despacho evita viajes improvisados en carreteras no habilitadas. |
| **RNF-05** | **Carbono neto cero y aspectos ambientales** | La selección de caminos más cortos con Dijkstra, la consolidación de pedidos de un mismo destino en un único recorrido y el rechazo preventivo de destinos inalcanzables reducen kilómetros recorridos innecesarios, disminuyendo directamente el consumo de combustible fósil y las emisiones de $\text{CO}_2$ de la flota vehicular. |
| **RNF-06** | **Costo total de la vida** | El uso de una única base de código liviana en .NET con estructuras en memoria de baja complejidad ($O(\log n)$ en AVL y matriz compacta $V \times V$) y persistencia en archivos JSON locales elimina costos de licencias, servidores dedicados y mantenimiento de sistemas gestores de bases de datos (SGBD), reduciendo el costo operativo durante todo el ciclo de vida del sistema. |
| **RNF-07** | **Recursos** | La replicación eventual ligera por eventos `fanout` de RabbitMQ y el uso de arreglos compactos minimizan el uso de RAM, CPU y ancho de banda de red, permitiendo desplegar sedes en computadoras estándar de oficinas o tiendas pequeñas sin hardware especializado. |
| **RNF-08** | **Aspectos culturales y sociales** | Conectar el catálogo global de las 4 sedes permite que comunidades fuera del Gran Área Metropolitana (como Cañas y Liberia en Guanacaste o la provincia de Limón) accedan a productos almacenados en San José o Alajuela desde su tienda local, promoviendo la equidad de acceso comercial y la integración regional en Costa Rica. |

---

## 2. DI2 — Propuesta de Dos Soluciones Diferenciables

Para el diseño de la arquitectura de almacenamiento local, sincronización de inventario global y distribución de pedidos se proponen **dos alternativas arquitectónicas genuinamente diferenciables** en sus estructuras de datos, patrón de comunicación y comportamiento en red:

### 2.1 Alternativa A — Arquitectura Orientada a Eventos con Árbol AVL, Matriz de Adyacencia y Réplica Local de Catálogo (RabbitMQ Fanout + Direct)

- **Catálogo local:** Cada sede indexa sus productos locales en un **Árbol AVL auto-balanceado** por código de producto, garantizando búsquedas, inserciones y actualizaciones en $O(\log n)$ incluso si el archivo JSON se carga ordenado ascendentemente (`AA01`–`AA20`).
- **Inventario global:** Cada sede mantiene su propia **copia local del catálogo global** (`Data/{SedeId}/globalStock.json` + memoria), sincronizada asíncronamente mediante un exchange `fanout` en RabbitMQ cada vez que cambia el stock en alguna sede. Así, consultar el catálogo global toma $0\text{ ms}$ de red y no se bloquea si otra sede tarda en responder.
- **Pedidos distribuidos:** Protocolo en dos fases sobre exchange `direct` por sede (`RESERVAR_STOCK` → `RESERVA_OK` → `CONFIRMAR_DESCUENTO` o `CANCELAR_RESERVA` con timeout y rollback).
- **Red de rutas:** Grafo no dirigido ponderado implementado con **Matriz de Adyacencia** (`int[,]`) + **Dijkstra** paso a paso con consolidación por destino.
- **Estadísticas:** **MergeSort** propio ($O(n \log n)$ garantizado y estable) sobre arreglos nativos para Peores Pedidos y recorrido lineal sobre `Venta[]` para Producto Estrella.

```mermaid
flowchart TB
    UI["Interfaz Web Local (wwwroot)"] --> API["Backend Sede (.NET Minimal API)"]
    API --> AVL["ArbolAVL (Catálogo Local O(log n))"]
    API --> GM["Graph Matriz de Adyacencia + Dijkstra"]
    API --> GS["Copia Local Catálogo Global (Data/Sede/globalStock.json)"]
    API --> MS["OrdenamientoPropio (MergeSort O(n log n))"]
    API <-->|Direct: Reservas/Rollback| RMQ(("RabbitMQ Broker"))
    API <-->|Fanout: Actualización de Stock| RMQ
    RMQ <--> Otras["Otras 3 Sedes Independientes"]
```

### 2.2 Alternativa B — Arquitectura de Consulta Síncrona Bajo Demanda (RPC) con Árbol N-ario por Categorías y Lista de Adyacencia

- **Catálogo local:** Árbol N-ario de 2 niveles agrupado por categoría (`Bebidas`, `Panadería`, `Carne`, etc.), donde cada categoría apunta a una **lista enlazada simple** de productos. Las consultas por código sin conocer la categoría degradan a $O(n)$ y dentro de categorías grandes a $O(k)$.
- **Inventario global:** **Sin réplica local**; cada vez que un dependiente abre el catálogo global o intenta registrar un pedido, la sede envía consultas RPC síncronas (`CONSULTAR_TODO`) a las otras 3 sedes y espera las 3 respuestas antes de mostrar resultados.
- **Red de rutas:** Representada mediante **Listas de Adyacencia** (menor memoria para grafos muy grandes y dispersos, pero no cumple con la matriz de adyacencia solicitada).
- **Estadísticas:** Ordenamiento por inserción (**InsertionSort**, $O(n^2)$ en el peor caso) sobre arreglos de pedidos entregados.

```mermaid
flowchart TB
    UI2["Interfaz Web Local"] --> API2["Backend Sede (RPC Síncrono)"]
    API2 --> Nario["Árbol N-ario por Categorías + Listas Simples O(n)"]
    API2 --> LA["Lista de Adyacencia + Dijkstra"]
    API2 --> IS["InsertionSort O(n^2)"]
    API2 -->|RPC Bloqueante en Cada Consulta| RMQ2(("RabbitMQ RPC"))
    RMQ2 -->|Espera 3 Respuestas Síncronas| Sedes2["Otras 3 Sedes"]
```

---

## 3. Comparativa de las Propuestas de Solución

| Criterio de Evaluación | Alternativa A (Eventos + AVL + Matriz + MergeSort) | Alternativa B (RPC Bajo Demanda + N-ario + Lista Adyacencia + InsertionSort) |
| :--- | :--- | :--- |
| **RF-01 / RNF-01 (Búsqueda catálogo local)** | $O(\log n)$ garantizado siempre gracias al auto-balanceo del Árbol AVL. | $O(n)$ al buscar por código sin categoría; riesgo de desbalanceo por categorías grandes. |
| **RF-02 / RNF-07 (Tráfico de red y recursos)** | Muy bajo: solo envía deltas pequeños por `fanout` al cambiar stock; lecturas locales instantáneas. | Alto: cada consulta del catálogo dispara tráfico RPC a las 3 sedes y bloquea si una sede cae. |
| **RF-06 / RNF-01 (Grafo Matriz de Adyacencia)** | **Cumple 100%** el requerimiento #8 (acceso a arista en $O(1)$). | **Incumple** el requerimiento #8 al usar listas de adyacencia. |
| **RF-08 (Ordenamiento Peores Pedidos)** | MergeSort: $O(n \log n)$ garantizado en mejor, promedio y peor caso; estable en empates. | InsertionSort: $O(n^2)$ cuando crece el historial de pedidos entregados. |
| **RNF-04 / RNF-05 (Seguridad vial y Carbono cero)** | Rechazo rápido de destinos inalcanzables y consolidación voraz de rutas con Dijkstra antes de despachar. | Mismo ahorro en ruta, pero mayor consumo energético de red y CPU por consultas RPC repetitivas. |
| **RNF-06 (Costo total de la vida)** | Menor carga de cómputo y tolerancia a fallos parciales (se puede consultar el catálogo aun con latencia en red). | Mayor fragilidad ante latencia de red o caída temporal de una sede, elevando costo operativo. |
| **RNF-08 (Impacto social/regional)** | Sedes regionales (Liberia/Limón) consultan stock nacional al instante sin bloqueos. | Sedes con enlaces más lentos sufren esperas en cada consulta de catálogo. |

---

## 4. Selección de la Solución

Se selecciona la **Alternativa A** por cuatro razones técnicas y de ingeniería determinantes:

1. **Justificación de la estructura jerárquica (`ArbolAVL`, RNF #7):** Al almacenarse los productos semilla en orden secuencial (`AA01` a `AA20`), un árbol binario de búsqueda (BST) simple se degradaría en una lista enlazada de altura $n$ ($O(n)$). El **Árbol AVL** aplica rotaciones simples y dobles automáticamente para mantener altura $\le 1.44 \log_2(n+2)$, garantizando $O(\log n)$ en búsqueda e inserción y un recorrido `InOrder` ordenado por código para mostrar el inventario local.
2. **Cumplimiento estricto del grafo matricial (RNF #8):** La matriz de adyacencia `int[,]` permite consultar pesos en $O(1)$ y ejecutar Dijkstra en $O(V^2)$ sobre la red vial de Costa Rica (13 ubicaciones, 15 rutas) con consumo mínimo de memoria.
3. **Resiliencia, recursos y costo total de la vida (RNF-06, RNF-07):** La réplica eventual local del catálogo global sincronizada por eventos `fanout` evita cuellos de botella de red y mantiene la operación fluida en hardware modesto sin SGBD.
4. **Eficiencia garantizada en reportes (RNF #9):** `MergeSort` ofrece rendimiento determinista $O(n \log n)$ sin depender de métodos nativos.

---

## 5. DI3 — Diseño de la Alternativa Seleccionada

### 5.1 Arquitectura de Componentes y Estructuras por Sede

Cada sede ejecuta la misma aplicación `.NET` con argumentos propios (`--sede`, `--id`, `--port`) y su carpeta aislada `ConviTEC/Data/{SedeId}/`, garantizando separación limpia entre interfaz (`wwwroot/`), servicios de negocio (`Services/`), estructuras de datos propias (`Structures/`), algoritmos (`Algorithms/`) y persistencia (`PersistenceService`).

```mermaid
flowchart LR
    subgraph Sede["Instancia Independiente de Sede (Ej: SJ :5001)"]
        W["Frontend Web (index.html + app.js)"] --> P["REST API (Program.cs)"]
        P --> INV["InventoryReservationService"]
        INV --> AVL["ArbolAVL (Catálogo Local)"]
        P --> GS["GlobalStockService (Copia Local)"]
        P --> ORD["OrderService"]
        P --> RUT["RoutingService"]
        RUT --> GR["Graph int[,] + Dijkstra"]
        P --> ST["StatsService"]
        ST --> MS["OrdenamientoPropio (MergeSort)"]
        INV --> FS["Data/{SedeId}/*.json"]
        GS --> FS
        ORD --> FS
    end
    P <--> RMQ(("RabbitMQ: direct + fanout"))
```

### 5.2 Protocolo Distribuido de Pedidos, Reservas y Rollback (RabbitMQ)

El flujo asegura consistencia sin base de datos compartida y evita viajes fallidos (aportando a **RNF-04** y **RNF-05**):

```mermaid
sequenceDiagram
    participant UI as Dependiente (Sede A)
    participant API as Sede A (OrderService)
    participant D as RoutingService (Dijkstra)
    participant RMQ as RabbitMQ Broker
    participant B as Sede B (Proveedora)

    UI->>API: POST /api/pedidos (productos + destino)
    API->>D: ExplicarDestinoInalcanzable(Sede A, destino)
    alt Destino inalcanzable (Ej: Liberia -> Cartago)
        D-->>API: Motivo de rechazo
        API-->>UI: 400 Rechazado (sin tocar inventarios)
    else Destino alcanzable
        API->>RMQ: Direct RESERVAR_STOCK -> sede.B
        RMQ->>B: Entrega solicitud de reserva
        B->>B: Valida stock en ArbolAVL y guarda Reservas.json
        B-->>RMQ: RESERVA_OK / RESERVA_RECHAZADA
        RMQ-->>API: Respuesta con CorrelationId
        alt Todas las sedes aceptan
            API-->>UI: 200 Pedido Pendiente
            Note over API,B: Al despachar (11:00 a.m. / 3:00 p.m.) via Dijkstra:
            API->>RMQ: Direct CONFIRMAR_DESCUENTO -> sede.B
            B->>B: Descuenta Inventario.json + reconstruye ArbolAVL
            B->>RMQ: Fanout ACTUALIZAR_STOCK -> Todas las sedes
        else Alguna sede falla o timeout
            API->>RMQ: Direct CANCELAR_RESERVA -> Sedes ya reservadas
            API-->>UI: 400 Pedido Rechazado y reservas liberadas
        end
    end
```

---

## 6. DI4 — Validación del Diseño Final

El diseño final se validó mediante compilación, auditoría estática del código, pruebas unitarias y pruebas integradas multi-sede frente a cada requerimiento y dimensión del atributo de diseño:

| ID / Dimensión | Criterio de Validación y Evidencia en el Sistema | Resultado |
| :--- | :--- | :--- |
| **RF-01 y RNF-01** | `InventoryReservationService` carga `Data/{SedeId}/Inventario.json` en `ArbolAVL`, ejecuta consultas locales por `ArbolInOrder()` (`GET /api/inventario/local`), búsquedas en $O(\log n)$ con `Buscar()`, e incorporación de unidades (`POST /api/inventario/agregar`). Auditoría de código confirma **0 usos** de `List<T>`, `Dictionary`, `Queue`, `Stack`, `HashSet` o LINQ. | ✅ Cumple |
| **RF-02 y RNF-02** | Cada sede mantiene su propia carpeta `Data/{SedeId}/` incluyendo `globalStock.json` aislado (sin archivos compartidos) y sincroniza cambios vía exchange `fanout` de RabbitMQ. Al cerrar con `Ctrl+C` y reabrir, `PersistenceService` reconstruye el `ArbolAVL`, pedidos, reservas y ventas desde JSON. | ✅ Cumple |
| **RF-03 y RF-04** | Pedido en `Liberia` hacia `Cañas` con stock ubicado en `San José` o `Alajuela` reserva por RabbitMQ y se **acepta** (traslado previo sin costo/tiempo). Pedido de `Liberia → Cartago` o `San José → Cañas` se **rechaza** antes de descontar stock con explicación clara, y fallos parciales ejecutan `CANCELAR_RESERVA`. | ✅ Cumple |
| **RF-05 y RF-06** | `Graph.LoadFromJson("Data/rutas.json")` carga las 15 rutas en `int[,]`. `RoutingService.CalcularSiguienteEntrega()` ejecuta Dijkstra desde `UbicacionActualVehiculo`, elige el destino más cercano, consolida múltiples pedidos de un mismo destino en 1 sola visita, actualiza ubicación y recalcula Dijkstra hasta completar la salida (11:00 a.m. o 3:00 p.m.). | ✅ Cumple |
| **RF-07 y RF-08** | Al entregarse cada pedido se registra `Venta` con `TiempoTrasladoMinutos` y `MontoTotal`. `StatsService` + `OrdenamientoPropio` calculan el Producto Estrella por ingresos y ordenan Peores Pedidos con `MergeSort` propio. Pruebas con listas vacías y `tiempo = 0` validan ausencia de excepciones y de `NaN`. | ✅ Cumple |
| **RNF-03 (Sedes dinámicas)** | `Program.cs` y `RabbitMqService.IniciarAsync(id)` soportan tanto las 4 sedes por defecto como sedes personalizadas pasadas por `--sede` y `--id` presentes en `rutas.json`. | ✅ Cumple |
| **RNF-04 (Salud y seguridad pública)** | Consolidar pedidos por destino y calcular rutas óptimas en 2 salidas fijas reduce el tiempo total en carretera de los repartidores y bloquea viajes a componentes sin conexión vial. | ✅ Cumple |
| **RNF-05 (Carbono neto cero y ambiental)** | El cálculo de rutas mínimas con Dijkstra + consolidación de entregas + rechazo preventivo de rutas inalcanzables minimizan kilómetros recorridos, combustible y emisiones de $\text{CO}_2$. | ✅ Cumple |
| **RNF-06 y RNF-07 (Costo total de vida y recursos)** | Ejecución ligera en .NET sin licencias de SGBD, memoria acotada ($O(\log n)$ AVL, matriz compacta) y bajo tráfico de red por eventos incrementales. | ✅ Cumple |
| **RNF-08 (Cultural y social)** | Clientes en Guanacaste (`Liberia`/`Cañas`) y el Caribe (`Limón`) pueden ordenar productos almacenados en el GAM (`San José`/`Alajuela`) desde su sede regional. | ✅ Cumple |

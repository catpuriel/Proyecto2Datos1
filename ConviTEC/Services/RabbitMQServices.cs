using System.Text.Json;
using ConviTEC.Models;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

/* Las sedes usan acronimos para no escribir todo el nombre.
Son constantes que se utilizan para indicar que el mensaje y la cola responda a una sede en especifico
Las sedes son:
    San José: SAN
    Limón: LIM
    Liberia: LIB
    Alajuela: ALA */

namespace ConviTEC.Services;

public class RabbitMqService
{
    private readonly ConnectionFactory factory; //Crea como la fabrica en donde van a ir los mensajes. No sé como explicarlo xd
    private IConnection? connection; // Es la conexión entre la maquina al broker
    private IChannel? publisherChannel; // Hace un canal en donde se publicaran los mensajes
    private IChannel? consumerChannel; // Es el canal en donde se reciben los mensajes
    private IChannel? inventoryConsumerChannel; //Aqui se anuncia los inventarios
    private const string ExchangeSedes = "convitec.sedes"; //Constantes de las Sedes
    private const string ExchangeInventario = "convitec.inventario"; //Es otra constante para ver el inventarip

/* Metodo creador
    Utiliza conexión local para el rabbit. Si hay plata podemos ponerlo en la nube.
    Si quieren ver la pagina el usuario es convitec y la contraseña esta en el archivo .env
    Van a tener que crearlo para probarlo.
    RECUERDENME PONER LAS INSTRUCCIONES EN EL README PARA QUE PUEDAN ACCEDER */
    public RabbitMqService()
    {
        string host = Environment.GetEnvironmentVariable("RABBITMQ_HOST") ?? "localhost";
        string username = Environment.GetEnvironmentVariable("RABBITMQ_USER")
            ?? throw new InvalidOperationException("Falta configurar RABBITMQ_USER.");
        string password = Environment.GetEnvironmentVariable("RABBITMQ_PASSWORD")
            ?? throw new InvalidOperationException("Falta configurar RABBITMQ_PASSWORD.");
        
        factory = new ConnectionFactory
        {
            HostName = host,
            UserName = username,
            Password = password
        };
        
    }
    public async Task IniciarAsync(string? sedeActualId = null) //Inicia la conexión del rabbit
    {
        connection ??= await factory.CreateConnectionAsync();
        publisherChannel ??= await connection.CreateChannelAsync();
        await publisherChannel.ExchangeDeclareAsync(exchange: ExchangeSedes,type: ExchangeType.Direct,durable: true);
        await publisherChannel.ExchangeDeclareAsync(exchange: ExchangeInventario,type: ExchangeType.Fanout,durable: true);
        string[] sedes = { "LIB", "ALA", "SJ", "LIM" };
        if (!string.IsNullOrWhiteSpace(sedeActualId))
        {
            bool yaExiste = false;
            for (int i = 0; i < sedes.Length; i++)
            {
                if (string.Equals(sedes[i], sedeActualId, StringComparison.OrdinalIgnoreCase))
                {
                    yaExiste = true;
                    break;
                }
            }
            if (!yaExiste)
            {
                string[] ampliado = new string[sedes.Length + 1];
                Array.Copy(sedes, ampliado, sedes.Length);
                ampliado[^1] = sedeActualId;
                sedes = ampliado;
            }
        }
        foreach (string sede in sedes) //Crea una cola por cada sede
        {
            string cola = $"sede.{sede}";
            await publisherChannel.QueueDeclareAsync(queue: cola,durable: true,exclusive: false,autoDelete: false);
            await publisherChannel.QueueBindAsync(queue: cola,exchange: ExchangeSedes,routingKey: cola);
            string colaInventario = $"inventario.{cola}";
            await publisherChannel.QueueDeclareAsync(queue: colaInventario,durable: true,exclusive: false,autoDelete: false);
            await publisherChannel.QueueBindAsync(queue: colaInventario,exchange: ExchangeInventario,routingKey: string.Empty);
        }
    }
    public async Task SolicitarPedidoAsync(string tipo, string sedeOrigen, string sedeDestino) //Literal manda un mensaje para el pedido
    {
        if (publisherChannel is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        var mensaje = new MensajeRabbit(tipo, sedeOrigen, sedeDestino);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(mensaje);
        string routingKey = $"sede.{sedeDestino}";
        var properties = new BasicProperties { Persistent = true };
        await publisherChannel.BasicPublishAsync(exchange: ExchangeSedes,routingKey: routingKey,mandatory: true,basicProperties: properties,body: body);
    }
    public async Task PublicarActualizacionInventarioAsync(ExistenciaSede existencia) //Manda un mensaje con el inventario acutalizado
    {
        if (publisherChannel is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(existencia);
        var properties = new BasicProperties { Persistent = true };
        await publisherChannel.BasicPublishAsync(exchange: ExchangeInventario,routingKey: string.Empty,mandatory: false,basicProperties: properties,body: body);
    }
    public async Task EscucharAsync(string sedeId, Func<MensajeRabbit, Task> procesarMensaje) //Escucha la cola
    {
        if (connection is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        IChannel channel = consumerChannel ??= await connection.CreateChannelAsync();
        string cola = $"sede.{sedeId}";
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, entrega) =>
        {
            MensajeRabbit? mensaje = JsonSerializer.Deserialize<MensajeRabbit>(entrega.Body.Span);
            if (mensaje is null)
                throw new InvalidDataException("El mensaje recibido no es válido.");
            await procesarMensaje(mensaje);
            await channel.BasicAckAsync(deliveryTag: entrega.DeliveryTag, multiple: false);
        };
        await channel.BasicConsumeAsync(queue: cola,autoAck: false,consumer: consumer);
    }
    public async Task EscucharActualizacionesInventarioAsync(string sedeId,Func<ExistenciaSede, Task> procesarActualizacion) //Escucha el inventario actualizado
    {
        if (connection is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        IChannel channel = inventoryConsumerChannel ??= await connection.CreateChannelAsync();
        string cola = $"inventario.sede.{sedeId}";
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, entrega) =>
        {
            ExistenciaSede? existencia = JsonSerializer.Deserialize<ExistenciaSede>(entrega.Body.Span);
            if (existencia is null)
                throw new InvalidDataException("La actualización de inventario no es válida.");
            await procesarActualizacion(existencia);
            await channel.BasicAckAsync(deliveryTag: entrega.DeliveryTag, multiple: false);
        };
        await channel.BasicConsumeAsync(queue: cola,autoAck: false,consumer: consumer);
    }
    // Envía una solicitud a otra sede y espera su respuesta hasta que venza el tiempo límite.
    public async Task<MensajeRabbit> SolicitarRespuestaAsync(MensajeRabbit solicitud,TimeSpan tiempoLimite)
    {
        // Evita continuar si quien llama pasó null.
        ArgumentNullException.ThrowIfNull(solicitud);
        // Estos recursos deben existir: IniciarAsync los crea al conectar con RabbitMQ.
        if (connection is null || publisherChannel is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        // Sin sede destino no se sabe a qué cola enviar la solicitud.
        if (string.IsNullOrWhiteSpace(solicitud.SedeDestino))
            throw new ArgumentException("La solicitud necesita una sede destino.");
        // Este identificador único sirve para reconocer la respuesta de esta solicitud.
        string correlationId = Guid.NewGuid().ToString();
        // Guardamos el identificador en el mensaje para que la otra sede lo copie al responder.
        solicitud.CorrelationId = correlationId;
        solicitud.SolicitudId = correlationId;
        // Abrimos un canal separado para recibir la respuesta.
        // "await using" lo cerrará al salir del método.
        await using IChannel replyChannel = await connection.CreateChannelAsync();
        // RabbitMQ crea una cola temporal con nombre automático.
        // Es exclusiva de esta conexión y se elimina cuando deja de usarse.
        var replyQueue = await replyChannel.QueueDeclareAsync(queue: "",durable: false,exclusive: true,autoDelete: true);
        // Guardamos el nombre para ponerlo en la solicitud y poder recibir ahí la respuesta.
        string replyQueueName = replyQueue.QueueName;
        solicitud.ReplyTo = replyQueueName;
        // Objeto que permite esperar una respuesta de forma asíncrona.
        var respuestaRecibida = new TaskCompletionSource<MensajeRabbit>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Consumidor que escucha únicamente la cola temporal de esta solicitud.
        var consumer = new AsyncEventingBasicConsumer(replyChannel);
        // Este código se ejecuta cuando RabbitMQ entrega un mensaje a la cola temporal.
        consumer.ReceivedAsync += (_, entrega) =>
        {
            try
            {
                // Convierte los bytes recibidos desde RabbitMQ al modelo MensajeRabbit.
                MensajeRabbit? respuesta = JsonSerializer.Deserialize<MensajeRabbit>(entrega.Body.Span);
                // Si el contenido no se pudo convertir, informa el error a quien espera.
                if (respuesta is null)
                    throw new InvalidDataException("La respuesta RabbitMQ no es válida.");
                // Solo aceptamos la respuesta que corresponde a esta solicitud.
                if (respuesta.CorrelationId == correlationId)
                    respuestaRecibida.TrySetResult(respuesta);
            }
            catch (JsonException error)
            {
                // La respuesta llegó, pero su JSON no se pudo leer.
                respuestaRecibida.TrySetException(error);
            }
            catch (InvalidDataException error)
            {
                // El JSON se leyó, pero no contenía un mensaje válido.
                respuestaRecibida.TrySetException(error);
            }
            // Indica que el callback terminó; no bloquea el hilo esperando la respuesta.
            return Task.CompletedTask;
        };
        // Empieza a escuchar la cola temporal.
        // autoAck: true significa que RabbitMQ considera recibido el mensaje automáticamente.
        string consumerTag = await replyChannel.BasicConsumeAsync(queue: replyQueueName,autoAck: true,consumer: consumer);
        try
        {
            // Convierte la solicitud completa a bytes JSON para enviarla.
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(solicitud);
            /* Metadatos de RabbitMQ. ReplyTo indica dónde responder y CorrelationId
            permite relacionar la respuesta con esta solicitud. */
            var properties = new BasicProperties
            {
                Persistent = true,
                CorrelationId = correlationId,
                ReplyTo = replyQueueName
            };
            // Envía el mensaje al exchange directo de sedes.
            // La routing key selecciona la cola de la sede destino.
            await publisherChannel.BasicPublishAsync(
                exchange: ExchangeSedes,
                routingKey: $"sede.{solicitud.SedeDestino}",
                mandatory: true,
                basicProperties: properties,
                body: body);
            // Espera hasta recibir la respuesta o hasta que venza tiempoLimite.
            return await respuestaRecibida.Task.WaitAsync(tiempoLimite);
        }
        finally
        {
            // Detiene al consumidor temporal y elimina su cola, incluso si hubo timeout
            // o un error al publicar/recibir.
            await replyChannel.BasicCancelAsync(consumerTag: consumerTag);
            await replyChannel.QueueDeleteAsync(queue: replyQueueName);
        }
    }
    // Envía la respuesta de una sede a la cola temporal que creó quien preguntó.
    public async Task ResponderAsync(MensajeRabbit solicitud,MensajeRabbit respuesta)
    {
        // Valida que ambos mensajes existan.
        ArgumentNullException.ThrowIfNull(solicitud);
        ArgumentNullException.ThrowIfNull(respuesta);
        // La conexión debe estar activa para publicar la respuesta.
        if (connection is null)
            throw new InvalidOperationException("Primero llama a IniciarAsync.");
        // La solicitud debe indicar una cola temporal y el identificador de correlación.
        if (string.IsNullOrWhiteSpace(solicitud.ReplyTo) ||
            string.IsNullOrWhiteSpace(solicitud.CorrelationId))
        {
            throw new InvalidOperationException("La solicitud no tiene una dirección de respuesta válida.");
        }
        // Copiamos identificadores para que quien espera pueda relacionar respuesta y solicitud.
        respuesta.CorrelationId = solicitud.CorrelationId;
        respuesta.SolicitudId = solicitud.SolicitudId;
        respuesta.PedidoId = solicitud.PedidoId;
        /* En la respuesta, la sede que recibió la solicitud pasa a ser el origen;
        quien hizo la solicitud pasa a ser el destino. */
        respuesta.SedeOrigen = solicitud.SedeDestino;
        respuesta.SedeDestino = solicitud.SedeOrigen;
        // Convierte la respuesta al formato JSON que entiende el otro proceso.
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(respuesta);
        // Incluye el identificador también en los metadatos de RabbitMQ.
        var properties = new BasicProperties
        {
            Persistent = true,
            CorrelationId = solicitud.CorrelationId
        };
        // Creamos un canal para publicar la respuesta y lo cerramos automáticamente al salir.
        await using IChannel responseChannel = await connection.CreateChannelAsync();
        // El exchange vacío es el exchange directo predeterminado de RabbitMQ.
        // En este caso, routingKey es el nombre de la cola temporal del solicitante.
        await responseChannel.BasicPublishAsync(
            exchange: "",
            routingKey: solicitud.ReplyTo,
            mandatory: true,
            basicProperties: properties,
            body: body);
    }
}

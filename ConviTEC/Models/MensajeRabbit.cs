namespace ConviTEC.Models;

public class MensajeRabbit
{
    // Acción solicitada o respuesta: RESERVAR_STOCK, RESERVA_OK,
    // RESERVA_RECHAZADA, CONFIRMAR_DESCUENTO o CANCELAR_RESERVA.
    public string Tipo { get; set; } = string.Empty;
    // Identifica el pedido completo; se conserva en todos sus mensajes.
    public string PedidoId { get; set; } = string.Empty;
    // Identifica esta operación concreta y permite relacionar solicitud y respuesta.
    public string SolicitudId { get; set; } = string.Empty;
    public string SedeOrigen { get; set; } = string.Empty;
    public string SedeDestino { get; set; } = string.Empty;
    // RabbitMQ usará estos campos para enviar y relacionar la respuesta.
    public string ReplyTo { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    // Se usa en respuestas de reserva o descuento.
    public bool? Aceptada { get; set; }
    public string MensajeRespuesta { get; set; } = string.Empty;
    // Productos y cantidades asociados a la solicitud.
    public DetallePedido[] Detalles { get; set; } = Array.Empty<DetallePedido>();
    public MensajeRabbit()
    {
    }
    // Se conserva para que siga funcionando el endpoint de prueba actual.
    public MensajeRabbit(string tipo, string sedeOrigen, string sedeDestino)
    {
        Tipo = tipo;
        SedeOrigen = sedeOrigen;
        SedeDestino = sedeDestino;
        PedidoId = Guid.NewGuid().ToString();
        SolicitudId = Guid.NewGuid().ToString();
    }
}
namespace ConviTEC.Models;

public class ReservaTemporal
{
    // Pedido que originó esta reserva.
    public string PedidoId { get; set; } = string.Empty;
    // Productos y cantidades que esta sede apartó para ese pedido.
    public DetallePedido[] Detalles { get; set; } = Array.Empty<DetallePedido>();
    // Estado de la reserva: "Activa", "Confirmada" o "Cancelada".
    public string Estado { get; set; } = "Activa";
}
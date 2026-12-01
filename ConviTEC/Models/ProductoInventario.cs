using System.Text.Json.Serialization;

namespace ConviTEC.Models;
// Representa una fila del Inventario.json local de una sede.
// Mantiene los campos del archivo para conservar nombre, precio y categoría
// cuando el servicio modifica únicamente la cantidad disponible.
public sealed class ProductoInventario
{
    [JsonPropertyName("codigo")]
    public string Codigo { get; set; } = string.Empty;

    [JsonPropertyName("nombre")]
    public string Nombre { get; set; } = string.Empty;

    [JsonPropertyName("descripcion")]
    public string Descripcion { get; set; } = string.Empty;

    [JsonPropertyName("categoria")]
    public string Categoria { get; set; } = string.Empty;

    [JsonPropertyName("precio")]
    public decimal Precio { get; set; }

    [JsonPropertyName("cantidadLocal")]
    public int CantidadLocal { get; set; }
}
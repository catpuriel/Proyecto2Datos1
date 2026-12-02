namespace ConviTEC.Models;

// Representa un producto tal como aparece en globalStock.json.
public sealed class GlobalStockProducto
{
    // Código que identifica el producto en todo el proyecto.
    public string Codigo { get; set; } = string.Empty;
    // Nombre que se muestra en el catálogo.
    public string Nombre { get; set; } = string.Empty;
    public string Descripcion { get; set; } = string.Empty;
    public string Categoria { get; set; } = string.Empty;
    public decimal Precio { get; set; }
    // Existencias conocidas para cada sede.
    public GlobalStockSede[] StockGlobal { get; set; } = Array.Empty<GlobalStockSede>();
}
// Representa la cantidad de un producto que hay en una sede.
public sealed class GlobalStockSede
{
    public string IdSede { get; set; } = string.Empty;
    public int Cantidad { get; set; }
}
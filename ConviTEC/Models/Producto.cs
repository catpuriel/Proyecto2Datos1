// Clase que representa un producto del catálogo

using System;
namespace ConviTEC.Models;

public class Producto
{
    public string Codigo { get; set; } = string.Empty;
    public string Nombre { get; set; } = string.Empty;
    public string Descripcion { get; set; } = string.Empty;
    public string Categoria { get; set; } = string.Empty;
    public double Precio { get; set; }
    public int CantidadLocal { get; set; }
    public ExistenciaSede[] StockGlobal { get; set; } = Array.Empty<ExistenciaSede>();
}

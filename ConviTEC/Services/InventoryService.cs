using ConviTEC.Models;
using ConviTEC.Structures;

namespace ConviTEC.Services;

public class InventoryService
{
    private ArbolAVL arbolInventarioLocal = new(); // Almacena los productos locales en un arbol AVL
    private Producto[] catalogoGlobal; // Almacena una copia del catalogo y existencias de todas las sedes.
    private string idSedeLocal;
    private string rutaInventarioLocal;
    private readonly object candado = new(); // Para manejo seguro de multiples peticiones

    public InventoryService(string idSede, string rutaInventarioLocal, string rutaGlobalStock, string? carpetaBaseData = null)
    {
        // Guardar datos de la sede local
        this.idSedeLocal = idSede.Trim().ToUpperInvariant();
        this.rutaInventarioLocal = rutaInventarioLocal;


        // Cargar array con productos locales y agregerlos al arbol
        Producto[] locales = PersistenceService.Cargar<Producto>(rutaInventarioLocal);

        foreach (var producto in locales)
        {
            arbolInventarioLocal.Insertar(producto);
        }

        // Cargar copia del catalogo global y stocks

        string carpetaData = carpetaBaseData ?? Path.GetDirectoryName(rutaGlobalStock) ?? "Data";

        catalogoGlobal = CargarCatalogoGlobalCruzado(rutaGlobalStock, carpetaData);
    }

    // -- Métodos privados --

    // Metodo para cargar el catalogo global desde stockGlobal, e informacion adicional de cada producto
    private Producto[] CargarCatalogoGlobalCruzado(string rutaGlobal, string carpetaData)
    {
        // 1. Cargamos el esqueleto de los 20 productos desde Data/globalStock.json
        Producto[] catalogo = PersistenceService.Cargar<Producto>(rutaGlobal);

        // Aseguramos que cada ExistenciaSede tenga asignado el código del producto
        for (int i = 0; i < catalogo.Length; i++)
        {
            if (catalogo[i].StockGlobal == null) continue;

            for (int s = 0; s < catalogo[i].StockGlobal.Length; s++)
            {
                catalogo[i].StockGlobal[s].Producto = catalogo[i].Codigo;
            }
        }

        // 2. Recorremos las 4 carpetas de sedes para cruzar metadatos y existencias
        string[] carpetasSedes = { "SJ", "ALA", "LIM", "LIB" };

        for (int c = 0; c < carpetasSedes.Length; c++)
        {
            string carpetaSede = carpetasSedes[c];
            string rutaInventarioSede = Path.Combine(carpetaData, carpetaSede, "Inventario.json");

            if (!File.Exists(rutaInventarioSede))
                continue;

            // PersistenceService nos devuelve los productos de esa sede
            Producto[] productosSede = PersistenceService.Cargar<Producto>(rutaInventarioSede);

            // Si el archivo de esa sede existe, reiniciamos primero su columna a 0
            // para que refleje exactamente lo que diga su Inventario.json actual
            for (int g = 0; g < catalogo.Length; g++)
            {
                ActualizarCantidadEnArregloSedes(catalogo[g], carpetaSede, 0);
            }

            // Cruzamos cada producto de la sede contra el catálogo global
            for (int p = 0; p < productosSede.Length; p++)
            {
                Producto prodSede = productosSede[p];

                for (int g = 0; g < catalogo.Length; g++)
                {
                    Producto prodGlobal = catalogo[g];

                    if (string.Equals(prodGlobal.Codigo, prodSede.Codigo, StringComparison.OrdinalIgnoreCase))
                    {
                        // Rellenamos descripción, categoría y precio si aún estaban vacíos
                        if (string.IsNullOrWhiteSpace(prodGlobal.Descripcion))
                            prodGlobal.Descripcion = prodSede.Descripcion;

                        if (string.IsNullOrWhiteSpace(prodGlobal.Categoria))
                            prodGlobal.Categoria = prodSede.Categoria;

                        if (prodGlobal.Precio <= 0 && prodSede.Precio > 0)
                            prodGlobal.Precio = prodSede.Precio;

                        // Sincronizamos el stock de esa sede en el espejo global
                        ActualizarCantidadEnArregloSedes(prodGlobal, carpetaSede, prodSede.CantidadLocal);
                        break;
                    }
                }
            }
        }

        return catalogo;
    }

    private static void ActualizarCantidadEnArregloSedes(Producto producto, string carpetaSede, int cantidad)
    {
        if (producto.StockGlobal != null)
        {
            for (int i = 0; i < producto.StockGlobal.Length; i++)
            {
                if (string.Equals(producto.StockGlobal[i].IdSede, carpetaSede, StringComparison.OrdinalIgnoreCase))
                {
                    producto.StockGlobal[i].Cantidad = cantidad;
                    producto.StockGlobal[i].Producto = producto.Codigo;
                    return;
                }
            }
        }

        // Si por alguna razón esa sede no venía en el arreglo StockGlobal, la agregamos con ArregloDinamico
        var dinamico = new ArregloDinamico<ExistenciaSede>();
        if (producto.StockGlobal != null)
        {
            for (int i = 0; i < producto.StockGlobal.Length; i++)
                dinamico.Agregar(producto.StockGlobal[i]);
        }

        dinamico.Agregar(new ExistenciaSede
        {
            IdSede = carpetaSede,
            Producto = producto.Codigo,
            Cantidad = cantidad
        });

        producto.StockGlobal = dinamico.AArreglo();
    }

}
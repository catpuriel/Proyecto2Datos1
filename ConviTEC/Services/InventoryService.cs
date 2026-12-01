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

    // -- Metodos publicos --

    // Retorno de todo el arbol local en un array InOrder
    public Producto[] ObtenerCatalogoLocal()
    {
        lock (candado)
        {
            return arbolInventarioLocal.ArbolInOrder();
        }
    }

    // Retorno del array del catalogo global
    public Producto[] ObtenerCatalogoGlobal()
    {
        lock (candado)
        {
            return (Producto[])catalogoGlobal.Clone(); //Copia de catalogoGlobal
        }
    }

    // Retorno de producto a partir del código. Usa el formato de los JSON (ej. "AA01")
    // Retorna null si codigo esta vacio
    // Retorna null si no se encuentra el producto a partir del código dado

    public Producto? BuscarProductoLocal(string codigo)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            return null;
        }

        lock (candado)
        {
            return arbolInventarioLocal.Buscar(codigo.Trim().ToUpperInvariant());
        }
    }

    // Metodos con sobrecarga para mantener espejo de memoria actualizado
    // Valida los valores dados de entrada
    public void ActualizarEspejoGlobal(string idSede, string codigoProducto, int nuevaCantidad)
    {
        if (string.IsNullOrWhiteSpace(idSede) || string.IsNullOrWhiteSpace(codigoProducto))
        {
            return;
        }
        if (nuevaCantidad < 0)
        {
            return;
        }

        lock (candado)
        {
            foreach (var productoGlobal in catalogoGlobal)
            {
                if (string.Equals(productoGlobal.Codigo, codigoProducto.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    ActualizarCantidadEnArregloSedes(productoGlobal, idSede.Trim().ToUpperInvariant(), nuevaCantidad);
                    break;
                }
            }
        }
    }

    // Sobrecarga para RabbitMQ
    public void ActualizarEspejoGlobal(ExistenciaSede existencia)
    {
        if (existencia != null)
        {
            ActualizarEspejoGlobal(existencia.IdSede, existencia.Producto, existencia.Cantidad);
        }
    }

    public ExistenciaSede AgregarStockLocal(string codigo, int cantidadAgregar)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            throw new ArgumentException("El código del producto es obligatorio.");
        }
        if (cantidadAgregar <= 0)
        {
            throw new ArgumentException("La cantidad a agregar debe ser mayor que 0.");
        }

        string codigoNorm = codigo.Trim().ToUpperInvariant(); //Manejar el codigo con mayusculas, ignorando numeros

        lock (candado)
        {
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm); //Busca el producto en el inventario local

            if (productoLocal != null)
            { // Se encuentra en el catalogo local
                productoLocal.CantidadLocal += cantidadAgregar;
            }
            else
            { // No se encuentra en catalogo local, intenta buscar en global
                Producto? productoGlobal = BusquedaEnCatalogoGlobal(codigoNorm);
                if (productoGlobal != null)
                { // Si existe en el catalogo global, utiliza esa base para crear una nueva instancia de producto
                    productoLocal = new Producto
                    {
                        Codigo = productoGlobal.Codigo,
                        Nombre = productoGlobal.Nombre,
                        Descripcion = productoGlobal.Descripcion,
                        Categoria = productoGlobal.Categoria,
                        Precio = productoGlobal.Precio,
                        CantidadLocal = cantidadAgregar
                    };

                    arbolInventarioLocal.Insertar(productoLocal);
                }
                else
                {
                    throw new KeyNotFoundException($"El producto {codigoNorm} no existe en el catálogo.");
                }
            }
            //Guardar en arbol ordenado en el Inventario.json de la sede respectiva
            PersistenceService.Guardar(rutaInventarioLocal, arbolInventarioLocal.ArbolInOrder());

            //Actualizar el espejo
            ActualizarEspejoGlobal(idSedeLocal, productoLocal.Codigo, productoLocal.CantidadLocal);

            return new ExistenciaSede
            {
                IdSede = idSedeLocal,
                Producto = productoLocal.Codigo,
                Cantidad = productoLocal.CantidadLocal
            };
        }
    }

    // Valida si hay suficiente stock de un producto para descontar
    public bool TieneStockLocal(string codigo, int cantidadRequerida)
    {
        if (string.IsNullOrWhiteSpace(codigo) || cantidadRequerida <= 0)
            return false;

        lock (candado)
        {
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigo.Trim().ToUpperInvariant());
            return productoLocal != null && productoLocal.CantidadLocal >= cantidadRequerida;
        }
    }

    public ExistenciaSede DescontarStockLocal(string codigo, int cantidadDescontar)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            throw new ArgumentException("El código del producto es obligatorio.");
        }
        if (cantidadDescontar <= 0)
        {
            throw new ArgumentException("La cantidad a descontar debe ser mayor que 0.");
        }

        string codigoNorm = codigo.Trim().ToUpperInvariant();

        lock (candado)
        {
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm);

            if (productoLocal == null)
            {
                throw new KeyNotFoundException($"El producto {codigoNorm} no existe en el inventario local.");
            }
            if (productoLocal.CantidadLocal < cantidadDescontar)
            {
                throw new InvalidOperationException($"Stock local insuficiente para {codigoNorm} (Disponible: {productoLocal.CantidadLocal})");
            }

            productoLocal.CantidadLocal -= cantidadDescontar;

            // Guardar actualizacion

            PersistenceService.Guardar(rutaInventarioLocal, arbolInventarioLocal.ArbolInOrder());

            // Actualizar espejo

            ActualizarEspejoGlobal(idSedeLocal, productoLocal.Codigo, productoLocal.CantidadLocal);

            // Retornar existencia

            return new ExistenciaSede
            {
                IdSede = idSedeLocal,
                Producto = productoLocal.Codigo,
                Cantidad = productoLocal.CantidadLocal
            };
        }
    }


    // -- Metodos privados --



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

    // Retorna el producto del catalogo global que coincide con el codigo
    // Retorna null si ninguno coincie
    private Producto? BusquedaEnCatalogoGlobal(string codigo)
    {
        foreach (var productoGlobal in catalogoGlobal)
        {
            if (string.Equals(productoGlobal.Codigo, codigo, StringComparison.OrdinalIgnoreCase))
            {
                return productoGlobal;
            }
        }
        return null;
    }
}
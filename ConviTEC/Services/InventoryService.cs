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
    private ArregloDinamico<ReservaTemporal> reservasActivas = new(); // Almacena las reservas temporales activa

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

    // -- Clases internas --

    private class ReservaTemporal
    {
        public string Codigo { get; set; } = string.Empty;
        public int CantidadReservada { get; set; }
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
    public void AplicarActualizacionGlobal(string sedeId, string codigo, int nuevoStock)
    {
        if (string.IsNullOrWhiteSpace(sedeId) || string.IsNullOrWhiteSpace(codigo))
        {
            return;
        }
        if (nuevoStock < 0)
        {
            return;
        }

        lock (candado)
        {
            foreach (var productoGlobal in catalogoGlobal)
            {
                if (string.Equals(productoGlobal.Codigo, codigo.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    ActualizarCantidadEnArregloSedes(productoGlobal, sedeId.Trim().ToUpperInvariant(), nuevoStock);
                    break;
                }
            }
        }
    }

    // Sobrecarga para RabbitMQ
    public void AplicarActualizacionGlobal(ExistenciaSede existencia)
    {
        if (existencia != null)
        {
            AplicarActualizacionGlobal(existencia.IdSede, existencia.Producto, existencia.Cantidad);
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
            AplicarActualizacionGlobal(idSedeLocal, productoLocal.Codigo, productoLocal.CantidadLocal);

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
            string codigoNorm = codigo.Trim().ToUpperInvariant();
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm);
            return productoLocal != null && productoLocal.CantidadLocal - ObtenerCantidadReservada(codigoNorm) >= cantidadRequerida;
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
            if (productoLocal.CantidadLocal - ObtenerCantidadReservada(codigoNorm) < cantidadDescontar)
            {
                throw new InvalidOperationException($"Stock local insuficiente para {codigoNorm} (Disponible: {productoLocal.CantidadLocal})");
            }

            productoLocal.CantidadLocal -= cantidadDescontar;

            // Guardar actualizacion

            PersistenceService.Guardar(rutaInventarioLocal, arbolInventarioLocal.ArbolInOrder());

            // Actualizar espejo

            AplicarActualizacionGlobal(idSedeLocal, productoLocal.Codigo, productoLocal.CantidadLocal);

            // Retornar existencia

            return new ExistenciaSede
            {
                IdSede = idSedeLocal,
                Producto = productoLocal.Codigo,
                Cantidad = productoLocal.CantidadLocal
            };
        }
    }

    public bool ReservarStockTemporal(string codigo, int cantidad)
    {
        if (string.IsNullOrWhiteSpace(codigo) || cantidad <= 0)
        {
            return false;
        }

        lock (candado)
        {
            // Obtener producto a partir de codigo
            string codigoNorm = codigo.Trim().ToUpperInvariant();

            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm);

            if (productoLocal == null)
            {
                return false;
            }

            // Cantidad disponible por diferencia
            int disponible = productoLocal.CantidadLocal - ObtenerCantidadReservada(codigoNorm);

            if (disponible < cantidad)
            {
                return false;
            }

            for (int i = 0; i < reservasActivas.Cantidad; i++)
            {
                ReservaTemporal r = reservasActivas.Obtener(i);
                if (codigoNorm == r.Codigo)
                { //Sumar a registro de reserva
                    r.CantidadReservada += cantidad;
                    return true;
                }
            }
            //Crear una nueva reserva
            reservasActivas.Agregar(new ReservaTemporal
            {
                Codigo = codigoNorm,
                CantidadReservada = cantidad
            });
            return true;
        }
    }

    // Retorna una lista con la cantidad de existencias de cada producto en la sede
    public ExistenciaSede[] ObtenerExistenciasLocales()
    {
        lock (candado)
        {
            Producto[] productos = arbolInventarioLocal.ArbolInOrder();
            ExistenciaSede[] existencias = new ExistenciaSede[productos.Length];

            for (int i = 0; i < productos.Length; i++)
            {
                Producto p = productos[i];
                int disponible = p.CantidadLocal - ObtenerCantidadReservada(p.Codigo);

                existencias[i] = new ExistenciaSede
                {
                    IdSede = idSedeLocal,
                    Producto = p.Codigo,
                    Cantidad = disponible > 0 ? disponible : 0
                };
            }

            return existencias;
        }
    }

    public ExistenciaSede ConfirmarReserva(string codigo, int cantidad)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            throw new ArgumentException("El código del producto es obligatorio.");
        }
        if (cantidad <= 0)
        {
            throw new ArgumentException("La cantidad a descontar debe ser mayor que 0.");
        }

        lock (candado)
        {
            string codigoNorm = codigo.Trim().ToUpperInvariant();

            //Obtiene el producto a partir del código y realiza validación
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm);

            if (productoLocal == null || productoLocal.CantidadLocal < cantidad)
            {
                throw new InvalidOperationException($"La cantidad de producto local es inferior a la solicitada");
            }

            bool reservaEncontrada = false;


            for (int i = 0; i < reservasActivas.Cantidad; i++)
            {
                ReservaTemporal reserva = reservasActivas.Obtener(i);
                if (codigoNorm == reserva.Codigo)
                {
                    reservaEncontrada = true;
                    if (reserva == null || reserva.CantidadReservada < cantidad)
                    {
                        throw new InvalidOperationException($"La cantidad reservada es inferior a la cantidad solicitado");
                    }

                    reserva.CantidadReservada -= cantidad;

                    // Eliminar reserva si llega a 0
                    if (reserva.CantidadReservada == 0)
                    {
                        reservasActivas.Eliminar(i);
                    }

                    break;
                }
            }

            if (!reservaEncontrada)
            {
                throw new InvalidOperationException($"No existe una reserva activa para el producto {codigoNorm}.");
            }


            // Descontar del arbol AVL
            productoLocal.CantidadLocal -= cantidad;

            // Guardado de persistencia
            PersistenceService.Guardar(rutaInventarioLocal, arbolInventarioLocal.ArbolInOrder());

            // Actualizar espejo
            AplicarActualizacionGlobal(idSedeLocal, productoLocal.Codigo, productoLocal.CantidadLocal);

            // Retorno de la existencia
            return new ExistenciaSede
            {
                IdSede = idSedeLocal,
                Producto = productoLocal.Codigo,
                Cantidad = productoLocal.CantidadLocal
            };
        }

    }

    public void LiberarReserva(string codigo, int cantidad)
    {
        if (string.IsNullOrWhiteSpace(codigo) || cantidad <= 0)
        {
            return;
        }

        lock (candado)
        {

            string codigoNorm = codigo.Trim().ToUpperInvariant();

            for (int i = 0; i < reservasActivas.Cantidad; i++)
            {
                ReservaTemporal r = reservasActivas.Obtener(i);
                if (codigoNorm == r.Codigo)
                {
                    r.CantidadReservada -= cantidad;

                    if (r.CantidadReservada <= 0)
                    {
                        reservasActivas.Eliminar(i);
                    }
                    break;
                }
            }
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

    // Metodo auxiliar para obtener la cantidad de un producto segun su codigo

    private int ObtenerCantidadReservada(string codigoNorm)
    {
        for (int i = 0; i < reservasActivas.Cantidad; i++)
        {
            ReservaTemporal r = reservasActivas.Obtener(i);
            if (string.Equals(r.Codigo, codigoNorm, StringComparison.OrdinalIgnoreCase))
            {
                return r.CantidadReservada;
            }
        }
        return 0;
    }
}
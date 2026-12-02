using ConviTEC.Models;
using ConviTEC.Structures;

namespace ConviTEC.Services;

public class InventoryService
{
    private ArbolAVL arbolInventarioLocal = new(); // Almacena los productos locales en un arbol AVL
    private Producto[] catalogoGlobal; // Almacena una copia del catalogo y existencias de todas las sedes.
    private string idSedeLocal;
    private string rutaInventarioLocal;
    private string rutaGlobalStock;
    private readonly object candado = new(); // Para manejo seguro de multiples peticiones
    private ArregloDinamico<ReservaTemporal> reservasActivas = new(); // Almacena las reservas temporales activa

    public InventoryService(string idSede, string rutaInventarioLocal, string rutaGlobalStock, string? carpetaBaseData = null)
    {
        // Guardar datos de la sede local
        this.idSedeLocal = idSede.Trim().ToUpperInvariant();
        this.rutaInventarioLocal = rutaInventarioLocal;
        this.rutaGlobalStock = rutaGlobalStock;

        // Cargar array con productos locales y agregarlos al arbol
        Producto[] locales = PersistenceService.Cargar<Producto>(rutaInventarioLocal);

        foreach (var producto in locales)
        {
            arbolInventarioLocal.Insertar(producto);
        }

        // Cargar copia aislada del catalogo global de esta sede (RNF-02) y sincronizar stock local
        catalogoGlobal = PersistenceService.Cargar<Producto>(rutaGlobalStock);
        SincronizarCatalogoGlobalConLocal();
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
                    if (!string.IsNullOrWhiteSpace(rutaGlobalStock))
                    {
                        PersistenceService.Guardar(rutaGlobalStock, catalogoGlobal);
                    }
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

    // Establece una cantidad exacta para un producto local existente respetando reservas activas
    public ExistenciaSede ActualizarStockExactoLocal(string codigo, int nuevaCantidad)
    {
        if (string.IsNullOrWhiteSpace(codigo))
        {
            throw new ArgumentException("El código del producto es obligatorio.");
        }
        if (nuevaCantidad < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(nuevaCantidad), "La cantidad no puede ser negativa.");
        }

        string codigoNorm = codigo.Trim().ToUpperInvariant();

        lock (candado)
        {
            Producto? productoLocal = arbolInventarioLocal.Buscar(codigoNorm);
            if (productoLocal == null)
            {
                throw new InvalidOperationException($"El producto {codigoNorm} no está en el inventario de {idSedeLocal}.");
            }

            int reservadas = ObtenerCantidadReservada(codigoNorm);
            if (nuevaCantidad < reservadas)
            {
                throw new InvalidOperationException(
                    $"No se puede dejar el inventario en {nuevaCantidad}: hay {reservadas} unidades reservadas.");
            }

            productoLocal.CantidadLocal = nuevaCantidad;
            PersistenceService.Guardar(rutaInventarioLocal, arbolInventarioLocal.ArbolInOrder());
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



    // Inicializa la copia aislada del catalogo global de esta sede sincronizando su propio ArbolAVL
    private void SincronizarCatalogoGlobalConLocal()
    {
        // Aseguramos que cada ExistenciaSede tenga asignado el código del producto
        // y reiniciamos primero la columna de esta sede a 0 para reflejar su Inventario.json real
        for (int i = 0; i < catalogoGlobal.Length; i++)
        {
            if (catalogoGlobal[i].StockGlobal != null)
            {
                for (int s = 0; s < catalogoGlobal[i].StockGlobal.Length; s++)
                {
                    catalogoGlobal[i].StockGlobal[s].Producto = catalogoGlobal[i].Codigo;
                }
            }

            ActualizarCantidadEnArregloSedes(catalogoGlobal[i], idSedeLocal, 0);
        }

        // Sincronizamos el stock y metadatos locales de esta sede desde el ArbolAVL
        Producto[] enArbol = arbolInventarioLocal.ArbolInOrder();

        for (int p = 0; p < enArbol.Length; p++)
        {
            Producto prodLocal = enArbol[p];
            Producto? prodGlobal = BusquedaEnCatalogoGlobal(prodLocal.Codigo);

            if (prodGlobal != null)
            {
                if (string.IsNullOrWhiteSpace(prodGlobal.Descripcion))
                    prodGlobal.Descripcion = prodLocal.Descripcion;

                if (string.IsNullOrWhiteSpace(prodGlobal.Categoria))
                    prodGlobal.Categoria = prodLocal.Categoria;

                if (prodGlobal.Precio <= 0 && prodLocal.Precio > 0)
                    prodGlobal.Precio = prodLocal.Precio;

                ActualizarCantidadEnArregloSedes(prodGlobal, idSedeLocal, prodLocal.CantidadLocal);
            }
        }

        if (!string.IsNullOrWhiteSpace(rutaGlobalStock))
        {
            PersistenceService.Guardar(rutaGlobalStock, catalogoGlobal);
        }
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
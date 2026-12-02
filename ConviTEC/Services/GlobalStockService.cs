using System.Text.Json;
using ConviTEC.Models;
namespace ConviTEC.Services;

public sealed class GlobalStockService
{
    // Protege el arreglo si llega más de una actualización al mismo tiempo.
    private readonly object mutex = new();

    // Ruta al archivo local que contiene la copia del stock global.
    private readonly string rutaArchivo;

    // El arreglo de productos que utiliza esta instancia de la sede.
    private GlobalStockProducto[] productos;

    // Estas opciones conservan el formato camelCase del JSON:
    // codigo, nombre, stockGlobal, idSede y cantidad.
    private static readonly JsonSerializerOptions opcionesJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
    public GlobalStockService(string rutaArchivo)
    {
        this.rutaArchivo = rutaArchivo;
        // El archivo debe existir y contener un arreglo JSON válido.
        string json = File.ReadAllText(rutaArchivo);
        productos = JsonSerializer.Deserialize<GlobalStockProducto[]>(
            json,
            opcionesJson)
            ?? throw new InvalidDataException(
                $"El catálogo global no contiene datos válidos: {rutaArchivo}");
    }
    // Devuelve una copia para que los endpoints no modifiquen el catálogo interno.
    public GlobalStockProducto[] ObtenerProductos()
    {
        lock (mutex)
        {
            var copia = new GlobalStockProducto[productos.Length];
            for (int i = 0; i < productos.Length; i++)
            {
                var existencias = new GlobalStockSede[productos[i].StockGlobal.Length];
                for (int j = 0; j < existencias.Length; j++)
                {
                    existencias[j] = new GlobalStockSede
                    {
                        IdSede = productos[i].StockGlobal[j].IdSede,
                        Cantidad = productos[i].StockGlobal[j].Cantidad
                    };
                }
                copia[i] = new GlobalStockProducto
                {
                    Codigo = productos[i].Codigo,
                    Nombre = productos[i].Nombre,
                    Descripcion = productos[i].Descripcion,
                    Categoria = productos[i].Categoria,
                    Precio = productos[i].Precio,
                    StockGlobal = existencias
                };
            }
            return copia;
        }
    }

    public GlobalStockProducto? BuscarProducto(string codigo)
    {
        if (string.IsNullOrWhiteSpace(codigo))
            return null;

        lock (mutex)
        {
            for (int i = 0; i < productos.Length; i++)
            {
                if (string.Equals(productos[i].Codigo, codigo, StringComparison.OrdinalIgnoreCase))
                {
                    return new GlobalStockProducto
                    {
                        Codigo = productos[i].Codigo,
                        Nombre = productos[i].Nombre,
                        Descripcion = productos[i].Descripcion,
                        Categoria = productos[i].Categoria,
                        Precio = productos[i].Precio
                    };
                }
            }
            return null;
        }
    }
    // Aplica al catálogo una existencia que llegó por el exchange fanout.
    public void Actualizar(ExistenciaSede existencia)
    {
        ArgumentNullException.ThrowIfNull(existencia);
        if (string.IsNullOrWhiteSpace(existencia.Producto) ||
            string.IsNullOrWhiteSpace(existencia.IdSede) ||
            existencia.Cantidad < 0)
        {
            throw new ArgumentException("La actualización de stock tiene datos incompletos o inválidos.");
        }
        lock (mutex)
        {
            // Encuentra el producto usando su código.
            int indiceProducto = -1;
            for (int i = 0; i < productos.Length; i++)
            {
                if (string.Equals(productos[i].Codigo,existencia.Producto,StringComparison.OrdinalIgnoreCase))
                {
                    indiceProducto = i;
                    break;
                }
            }
            // No inventamos productos en el catálogo: la semilla debe contenerlo.
            if (indiceProducto < 0)
            {
                throw new InvalidOperationException(
                    $"El producto {existencia.Producto} no existe en el catálogo global.");
            }
            GlobalStockProducto producto = productos[indiceProducto];
            int indiceSede = -1;
            // Busca si ya hay una cantidad registrada para esta sede.
            for (int i = 0; i < producto.StockGlobal.Length; i++)
            {
                if (string.Equals(producto.StockGlobal[i].IdSede,existencia.IdSede,StringComparison.OrdinalIgnoreCase))
                {
                    indiceSede = i;
                    break;
                }
            }
            var nuevaFila = new GlobalStockSede
            {
                IdSede = existencia.IdSede,
                Cantidad = existencia.Cantidad
            };
            if (indiceSede >= 0)
            {
                // Reemplaza la cantidad anterior de esa sede.
                producto.StockGlobal[indiceSede] = nuevaFila;
            }
            else
            {
                // Agrega una fila si el producto todavía no tenía esa sede.
                var filas = new GlobalStockSede[producto.StockGlobal.Length + 1];
                Array.Copy(producto.StockGlobal, filas, producto.StockGlobal.Length);
                filas[^1] = nuevaFila;
                producto.StockGlobal = filas;
            }
            // Guarda el cambio para que esta sede conserve la copia actualizada.
            File.WriteAllText(rutaArchivo,JsonSerializer.Serialize(productos, opcionesJson));
        }
    }
}
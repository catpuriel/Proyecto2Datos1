//Estructura jerárquica de árbol AVL
// Para fines de este proyecto, se tomarán los últimos dos dígitos en el código de cada producto
// para realizar cálculos de inserción en el árbol AVL (Ej. de AA04, solo tomará el "04" y compara
// con los nodos del árbol)

using System;
using System.Diagnostics.Contracts;
using System.Globalization;
using System.Runtime.ExceptionServices;
using ConviTEC.Models;

namespace ConviTEC.Structures;
public class NodoAVL
{
    public Producto producto;
    public NodoAVL? left;
    public NodoAVL? right;
    public int altura;

    public NodoAVL(Producto producto, NodoAVL? left = null, NodoAVL? right = null)
    {
        this.producto = producto;
        this.left = left;
        this.right = right;
        altura = 0;
    }
}

public class ArbolAVL
{
    private const int DesbalancePermitido = 1;
    private NodoAVL? raiz;

    //---Metodos publicos---

    public void Insertar(Producto valor)
    {
        raiz = Insertar(valor, raiz);
    }

    // Metodo de busqueda por codigo, retornara null si no encuentra un producto con el codigo especificado
    public Producto? Buscar(string codigo)
    {
        // Revision previa del parametro dado, extrae además el valor de los dígitos
        if (string.IsNullOrWhiteSpace(codigo) || codigo.Length < 2 || !int.TryParse(codigo.Substring(codigo.Length - 2), out int clave))
        {
            return null;
        }

        return Buscar(clave, codigo, raiz);
    }
    // Metodo de eliminacion de nodo publico.
    public bool Eliminar(string codigo)
    {

        //Comprobacion de existencia con el metodo Buscar

        Producto? encontrado = Buscar(codigo);
        if (encontrado is null)
        {
            return false;
        }

        raiz = Eliminar(ObtenerClave(encontrado.Codigo), raiz);
        return true;
    }
    // Metodo de retorno de arbol en forma de array
    public Producto[] ArbolInOrder()
    {
        int totalNodos = ContarNodos(raiz);
        Producto[] ArrayInOrder = new Producto[totalNodos];
        int indice = 0;

        InOrder(raiz, ArrayInOrder, ref indice);
        return ArrayInOrder;
    }


    //---Metodos privados---

    // Metodo para obtener últimos 2 dígitos del código
    private int ObtenerClave(string codigo)
    {
        return int.Parse(codigo.Substring(codigo.Length - 2));
    }

    // Metodo para calcular la altura, retorna -1 si el nodo es null
    private int Altura(NodoAVL? n)
    {
        return n is null ? -1 : n.altura;
    }

    // Metodo de inserción privada
    private NodoAVL Insertar(Producto valor, NodoAVL? n)
    {
        if (n == null)
        {
            return new NodoAVL(valor);
        }

        if (ObtenerClave(valor.Codigo) < ObtenerClave(n.producto.Codigo))
        {
            n.left = Insertar(valor, n.left);
        }
        else if (ObtenerClave(valor.Codigo) > ObtenerClave(n.producto.Codigo))
        {
            n.right = Insertar(valor, n.right);
        }
        return Balance(n)!;
    }

    // Metodo de busqueda privado. Se asume que no hay claves numericas repetidas

    private Producto? Buscar(int claveBusqueda, string codigoOriginal, NodoAVL? n)
    {

        // Comprobar que existe raiz
        if (n is null)
        {
            return null;
        }

        int claveActual = ObtenerClave(n.producto.Codigo);

        if (claveBusqueda < claveActual)
        {
            return Buscar(claveBusqueda, codigoOriginal, n.left);
        }
        if (claveBusqueda > claveActual)
        {
            return Buscar(claveBusqueda, codigoOriginal, n.right);
        }

        return n.producto.Codigo == codigoOriginal.Trim().ToUpperInvariant() ? n.producto : null;
    }

    // Metodo de eliminacion privado.

    private NodoAVL? Eliminar(int clave, NodoAVL? n)
    {

        if (n is null)
        {
            return null;
        }

        int claveActual = ObtenerClave(n.producto.Codigo);

        if (clave < claveActual)
        {
            n.left = Eliminar(clave, n.left);
        }
        else if (clave > claveActual)
        {
            n.right = Eliminar(clave, n.right);
        }
        else
        {
            if (n.left is not null && n.right is not null)
            {
                NodoAVL sucesor = EncontrarMinimo(n.right);
                n.producto = sucesor.producto;
                n.right = Eliminar(ObtenerClave(sucesor.producto.Codigo), n.right);
            }
            else
            {
                n = (n.left is not null) ? n.left : n.right;
            }
        }
        return Balance(n);
    }


    // Metodo de rebalance del arbol
    private NodoAVL? Balance(NodoAVL? n)
    {
        if (n is null)
        {
            return n;
        }

        if (Altura(n.left) - Altura(n.right) > DesbalancePermitido)
        {
            if (Altura(n.left!.left) >= Altura(n.left.right))
            {
                n = RotacionLL(n);
            }
            else
            {
                n = RotacionLR(n);
            }
        }
        else if (Altura(n.right) - Altura(n.left) > DesbalancePermitido)
        {
            if (Altura(n.right!.right) >= Altura(n.right.left))
            {
                n = RotacionRR(n);
            }
            else
            {
                n = RotacionRL(n);
            }
        }

        n.altura = Math.Max(Altura(n.left), Altura(n.right)) + 1;
        return n;
    }

    //-Metodos de rotacion-

    private NodoAVL RotacionLL(NodoAVL k2)
    {
        NodoAVL k1 = k2.left!;
        k2.left = k1.right;
        k1.right = k2;

        k2.altura = Math.Max(Altura(k2.left), Altura(k2.right)) + 1;
        k1.altura = Math.Max(Altura(k1.left), k2.altura) + 1;

        return k1;
    }
    private NodoAVL RotacionRR(NodoAVL k1)
    {
        NodoAVL k2 = k1.right!;
        k1.right = k2.left;
        k2.left = k1;

        k1.altura = Math.Max(Altura(k1.left), Altura(k1.right)) + 1;
        k2.altura = Math.Max(Altura(k2.right), k1.altura) + 1;

        return k2;
    }
    private NodoAVL RotacionLR(NodoAVL k3)
    {
        k3.left = RotacionRR(k3.left!);
        return RotacionLL(k3);
    }
    private NodoAVL RotacionRL(NodoAVL k1)
    {
        k1.right = RotacionLL(k1.right!);
        return RotacionRR(k1);
    }

    //Métodos de orden, conteo y hayar valores

    private NodoAVL EncontrarMinimo(NodoAVL n)
    {
        while (n.left is not null)
        {
            n = n.left;
        }
        return n;
    }

    private NodoAVL EncontrarMaximo(NodoAVL n)
    {
        while (n.right is not null)
        {
            n = n.right;
        }
        return n;
    }

    private int ContarNodos(NodoAVL? n)
    {
        if (n is null)
        {
            return 0;
        }
        return 1 + ContarNodos(n.left) + ContarNodos(n.right);
    }

    private void InOrder(NodoAVL? n, Producto[] arreglo, ref int indice)
    {
        if (n is null)
        {
            return;
        }
        InOrder(n.left, arreglo, ref indice);
        arreglo[indice++] = n.producto;
        InOrder(n.right, arreglo, ref indice);
    }

}
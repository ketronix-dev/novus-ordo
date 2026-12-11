using System.Collections.Generic;

namespace NovusOrdo;

/// <summary>
/// A simple pool of reusable lists, so triangulating multiple meshes doesn't
/// allocate fresh buffers each time.
/// </summary>
public static class ListPool<T>
{
    // One pool per thread: chunks triangulate in parallel (HexGrid.Update), and a
    // list is always taken and returned on the same thread.
    [System.ThreadStatic] private static Stack<List<T>> _stack;

    private static Stack<List<T>> Stack => _stack ??= new Stack<List<T>>();

    public static List<T> Get()
    {
        return Stack.Count > 0 ? Stack.Pop() : new List<T>();
    }

    public static void Add(List<T> list)
    {
        list.Clear();
        Stack.Push(list);
    }
}

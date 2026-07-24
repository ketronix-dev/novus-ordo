using System;
using Godot;
class Test { static void Main() { Console.WriteLine(string.Join(", ", Enum.GetNames(typeof(Mesh.ArrayType)))); } }

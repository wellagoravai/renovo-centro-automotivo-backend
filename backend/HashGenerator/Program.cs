using BCrypt.Net;
using System;

class Program
{
    static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Uso: dotnet run -- <senha>");
            return 1;
        }

        Console.WriteLine($"Hash: {BCrypt.Net.BCrypt.HashPassword(args[0])}");
        return 0;
    }
}

using MdModManager.Services;

if (args.Length != 1 || !int.TryParse(args[0],out int size) || size is <= 0 or > 33554432) return 2;
var data = new byte[size];
using var input = Console.OpenStandardInput();
input.ReadExactly(data);
var value = ModVersionReader.Read(data);
if (value == null) return 1;
Console.WriteLine(value);
return 0;

using System.Reflection;
using SimpleVideoEditor.Media;
using SimpleVideoEditor.Media.Tests;

if (args.Length == 0) { Console.WriteLine("Say which folder holds the test videos, and maybe a word from the names of the checks you want."); return 2; }
Console.OutputEncoding = System.Text.Encoding.UTF8;
Films.Folder = Path.GetFullPath(args[0]);
Check.Only = args.ElementAtOrDefault(1);
Check.Inside = args.Length > 2;

// Every class here with a method called All holds checks. A new file is all it takes to add some.
using (var engine = new Engine(Directory.CreateTempSubdirectory("sve-cache-").FullName))
    foreach (var all in typeof(Check).Assembly.GetTypes().OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => t.GetMethod("All", BindingFlags.Public | BindingFlags.Static)).OfType<MethodInfo>())
        await (Task)all.Invoke(null, all.GetParameters().Length == 0 ? [] : [engine])!;
return Check.Finish();

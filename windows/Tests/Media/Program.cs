using SimpleVideoEditor.Media.Tests;

if (args.Length == 0) { Console.WriteLine("Say which folder holds the test videos."); return 2; }
Console.OutputEncoding = System.Text.Encoding.UTF8;
Films.Folder = Path.GetFullPath(args[0]);
Check.Only = args.ElementAtOrDefault(1);

await Facts.All();
await PlayerFacts.All();
await WriterFacts.All();
return Check.Finish();

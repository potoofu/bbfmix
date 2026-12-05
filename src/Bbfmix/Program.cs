using System.CommandLine;
using Bbfmix;

var root = Cli.Build();
var parse = root.Parse(args);
Cli.StartLogging(parse, args);
return await parse.InvokeAsync();

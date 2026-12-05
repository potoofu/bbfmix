using System.CommandLine;
using Bbfmix;

var root = Cli.Build();
return await root.Parse(args).InvokeAsync();

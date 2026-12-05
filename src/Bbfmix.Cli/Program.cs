using System.CommandLine;
using Bbfmix.Cli;

var root = Cli.Build();
return await root.Parse(args).InvokeAsync();

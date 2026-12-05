using Bbfmix.Core.Logging;

namespace Bbfmix.Core.Tests;

[CollectionDefinition("Log", DisableParallelization = true)]
public sealed class LogCollection;

[Collection("Log")]
public sealed class LogTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bbfmix-log-");

    private string LogFile => Path.Combine(_dir.FullName, "state", "bbfmix.log");

    public void Dispose()
    {
        Log.Configure(null, verbose: false, echo: false);
        _dir.Delete(recursive: true);
    }

    [Fact]
    public void Info_and_up_are_written_and_debug_only_when_verbose()
    {
        Log.Configure(LogFile, verbose: false, echo: false);
        Log.Debug("detail");
        Log.Info("changed something");
        Log.Error("broke", new InvalidOperationException("why"));

        var text = File.ReadAllText(LogFile);
        Assert.DoesNotContain("detail", text);
        Assert.Contains("INFO  [", text);
        Assert.Contains("changed something", text);
        Assert.Contains("System.InvalidOperationException: why", text);

        Log.Configure(LogFile, verbose: true, echo: false);
        Log.Debug("detail");
        Assert.Contains("DEBUG", File.ReadAllText(LogFile));
    }

    [Fact]
    public void Writes_in_a_batch_are_details()
    {
        Log.Configure(LogFile, verbose: false, echo: false);
        Log.DeviceWrite("Main-Out AN1", 100, 200);
        using (Log.Batch())
        {
            Log.DeviceWrite("Main-Out AN2", 100, 200);
        }

        Log.DeviceWrite("Main-Out PH3", null, 4);

        var text = File.ReadAllText(LogFile);
        Assert.Contains("write Main-Out AN1: 100 → 200", text);
        Assert.DoesNotContain("AN2", text);
        Assert.Contains("write Main-Out PH3: 4", text);
    }

    [Fact]
    public void A_big_log_is_rotated_and_tail_reads_across_both()
    {
        Log.Configure(LogFile, verbose: false, echo: false);
        Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
        File.WriteAllText(LogFile, new string('x', (int)Log.MaxBytes + 1) + "\nold last line\n");

        Log.Info("new first line");
        Assert.True(File.Exists(LogFile + ".1"));
        Assert.True(new FileInfo(LogFile).Length < 1000);
        Assert.Equal("old last line", Log.Tail(2)[0]);
        Assert.EndsWith("new first line", Log.Tail(2)[1]);
    }

    [Fact]
    public void A_log_that_cannot_be_written_is_skipped()
    {
        File.WriteAllText(Path.Combine(_dir.FullName, "file"), "");
        Log.Configure(Path.Combine(_dir.FullName, "file", "bbfmix.log"), verbose: false, echo: false); // parent is a file
        Log.Info("nowhere to go"); // no exception
        Assert.Empty(Log.Tail(5));
    }
}

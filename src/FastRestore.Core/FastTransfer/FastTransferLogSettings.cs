namespace FastRestore.Core.FastTransfer;

/// <summary>
/// The FastTransfer settings file FastRestore passes with <c>--settingsfile</c>: console only, one short line per event
/// (time, level, message), instead of FastTransfer's default line (date and zone, application, run id, level padded to
/// 12, target table) that hides the message in the run log.
/// </summary>
public static class FastTransferLogSettings
{
    public const string FileName = "FastRestore_FastTransfer_Settings.json";

    public const string ConsoleTemplate = "{Timestamp:HH:mm:ss} {Level:u3} {Message:lj}{NewLine}{Exception}";

    public const string Json = @"{
  ""Serilog"": {
    ""Using"": [ ""Serilog.Sinks.Console"" ],
    ""MinimumLevel"": ""Information"",
    ""WriteTo"": [
      { ""Name"": ""Console"", ""Args"": { ""outputTemplate"": """ + ConsoleTemplate + @""" } }
    ],
    ""Enrich"": [ ""FromLogContext"" ],
    ""Properties"": { ""Application"": ""FastTransfer"" }
  }
}
";
}

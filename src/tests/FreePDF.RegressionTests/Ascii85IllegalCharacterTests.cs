// What the ASCII85 decoder logs for characters outside its alphabet. Original fixtures; MIT, see LICENSE.
using System.Text;
using Microsoft.Extensions.Logging;
using PdfSharp.Logging;
using PdfSharp.Pdf.Filters;
using Xunit;

namespace FreePDF.RegressionTests;

// Tests that replace the global logger factory. They run alone, so that no other test changes the factory or writes
// to it while they count messages.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GlobalLogHostCollection
{
    public const string Name = "Global log host";
}

[Collection(GlobalLogHostCollection.Name)]
public class Ascii85IllegalCharacterTests
{
    // The decoder skips a character outside the ASCII85 alphabet. It logged an error for each one: a 65 MB stream of
    // them made 65 million calls, each with its own argument array. It logs once per stream now, with the count.
    [Fact]
    public void Illegal_characters_are_logged_once_per_stream()
    {
        var data = Encoding.ASCII.GetBytes(new string('{', 10_000) + "@:E^~>");
        var logs = new CollectingLoggerFactory();
        LogHost.Factory = logs;
        byte[] decoded;
        try
        {
            decoded = new Ascii85Decode().Decode(data, (FilterParms?)null);
        }
        finally
        {
            LogHost.ResetLogging();
        }

        Assert.Equal(3, decoded.Length);
        var message = Assert.Single(logs.Messages, message => message.Contains("ASCII85"));
        Assert.StartsWith("Error: ", message);
        Assert.Contains("10000", message);
    }

    sealed class CollectingLoggerFactory : ILoggerFactory, ILogger
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Messages = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Enqueue($"{logLevel}: {formatter(state, exception)}");
    }
}

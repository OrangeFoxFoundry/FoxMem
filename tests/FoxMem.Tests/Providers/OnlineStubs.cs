using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace FoxMem.Tests.Providers;

/// <summary>Stands in for an online provider's servers, so that tests need neither a network nor a real key.</summary>
internal static class OnlineStubs
{
    public static string Events(params string[] events) => string.Concat(events.Select(data =>
        $"event: {JsonNode.Parse(data)!["type"]}\ndata: {data}\n\n"));

    public static async Task<List<JsonNode>> ReadAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            return text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonNode.Parse(line["data: ".Length..])!).ToList();
        }
    }

    public sealed class StubNetwork : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Reply { get; set; } = "";
        public HttpContent? Body { get; set; }
        public List<(string Address, string Headers, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Headers.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(Status)
            {
                Content = Body ?? new StringContent(Reply, Encoding.UTF8,
                    Reply.StartsWith('{') ? "application/json" : "text/event-stream")
            };
        }
    }

    /// <summary>Sends its text, then waits for more until it is closed.</summary>
    public sealed class UnfinishedStream(string text) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Closed => _closed.Task;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            if (count == 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return count;
        }

        protected override void Dispose(bool disposing)
        {
            _closed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    public sealed class StubLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception) + exception);
    }
}

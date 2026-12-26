using System.Net;
using System.Net.Http.Headers;

namespace Strizh.Tests;

/// <summary>Сервер вместо интернета: отвечает функция теста, а все запросы запоминаются.</summary>
sealed class FakeServer(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    public readonly List<(HttpRequestMessage Request, string Body)> Requests = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellation);
        HttpResponseMessage response;
        lock (Requests)
        {
            Requests.Add((request, body));
            response = answer(request, body);
        }
        await Task.Yield();
        return response;
    }

    public static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(text) };

    public static (long From, long To) RangeOf(HttpRequestMessage request)
    {
        var range = RangeHeaderValue.Parse(request.Headers.GetValues("Range").Single()).Ranges.Single();
        return (range.From!.Value, range.To!.Value);
    }

    /// <summary>Часть файла, как её отдаёт сервер видео.</summary>
    public static HttpResponseMessage Part(byte[] file, HttpRequestMessage request)
    {
        var (from, to) = RangeOf(request);
        return new(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(file[(int)from..(int)(to + 1)]) };
    }
}

using System.Net;
using System.Text;

namespace ProductsFlow.Security.Identity.Tests;

/// <summary>
/// Подменяет только HTTP-ответ доверенного JWKS endpoint.
/// </summary>
internal sealed class JwksTestHandler : HttpMessageHandler
{
    internal string Body
    {
        get;
        set;
    } = "{\"keys\":[]}";

    internal int Calls
    {
        get;
        private set;
    }

    internal bool Fail
    {
        get;
        set;
    }

    internal Task? ResponseGate
    {
        get;
        set;
    }

    internal TaskCompletionSource Entered
    {
        get;
    } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Assert.Equal("https://identity.example/.well-known/jwks.json", request.RequestUri!.AbsoluteUri);
        Calls++;
        Entered.TrySetResult();
        if (ResponseGate is { } gate)
        {
            await gate.WaitAsync(cancellationToken);
        }

        return new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
        {
            Content = new StringContent(Body, Encoding.UTF8, "application/json")
        };
    }
}

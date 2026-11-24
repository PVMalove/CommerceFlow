using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using ProductsFlow.Security.Identity.Abstractions;

namespace ProductsFlow.Security.Identity.Tests;

/// <summary>
/// Проверяет RSA-подписи, срок действия, издателя, аудиторию и ограничение обновлений JWKS.
/// </summary>
public class JwksAccessTokenVerifierTests
{
    /// <summary>
    /// Проверяет совместимость с токеном Python и использование кэша при параллельных проверках.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после всех проверок подписи.</returns>
    [Fact]
    public async Task VerifiesPythonCompatibleTokenAndCachesSigningKeyAsync()
    {
        using var key = new IdentitySigningKey();
        await using var services = Services(key);
        var clock = services.GetRequiredService<IdentityTestClock>();
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        var subject = Guid.NewGuid();
        var token = key.Token(clock.Now, subject);
        var transport = services.GetRequiredService<JwksTestHandler>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.ResponseGate = gate.Task;
        var requests = Enumerable.Range(0, 20).Select(_ => verifier.VerifyAsync(token)).ToArray();
        await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, transport.Calls);
        gate.TrySetResult();
        var results = await Task.WhenAll(requests);
        Assert.All(results, result => Assert.Equal(subject, result.Value));
        Assert.Equal(1, services.GetRequiredService<JwksTestHandler>().Calls);
    }

    /// <summary>
    /// Проверяет отказ для неправильной подписи, издателя, срока, аудитории и некорректного subject.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки набора недопустимых токенов.</returns>
    [Fact]
    public async Task RejectsInvalidCryptographicAndClaimContractsAsync()
    {
        using var key = new IdentitySigningKey();
        using var other = new IdentitySigningKey();
        await using var services = Services(key);
        var now = services.GetRequiredService<IdentityTestClock>().Now;
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        var missingExpiration = new JwtSecurityToken("identity-service", null,
            [new Claim("sub", Guid.NewGuid().ToString())],
            null, null, new SigningCredentials(new SymmetricSecurityKey(new byte[32]), SecurityAlgorithms.HmacSha256));
        string[] invalid =
        [
            "not-a-token", "a.b.c", other.Token(now, kid: key.Kid), key.Token(now, issuer: "attacker"),
            key.Token(now, expires: now.AddSeconds(-1)), key.Token(now, notBefore: now.AddMinutes(1)),
            key.Token(now, audience: "other-api"),
            key.Token(now, includeKid: false), key.Token(now, includeExpiration: false),
            key.Token(now, subject: Guid.Empty),
            key.Token(now, claims: [new Claim("sub", "not-a-guid")]), key.Token(now, claims: []),
            key.Token(now,
                claims: [new Claim("sub", Guid.NewGuid().ToString()), new Claim("sub", Guid.NewGuid().ToString())]),
            key.Token(now,
                claims:
                [
                    new Claim("sub", Guid.NewGuid().ToString()),
                    new Claim("iat", now.AddHours(1).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
                ]),
            new JwtSecurityTokenHandler().WriteToken(missingExpiration)
        ];
        foreach (var token in invalid)
        {
            var result = await verifier.VerifyAsync(token);
            Assert.True(result.IsFailure);
            Assert.Equal("UNAUTHORIZED", result.Error.Code);
            Assert.DoesNotContain(token, result.Error.Description);
        }
    }

    /// <summary>
    /// Проверяет ротацию ключей и ограничение обновлений при потоке неизвестных kid.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после обновления и истечения окна подавления.</returns>
    [Fact]
    public async Task RefreshesRotatedKeysAndThrottlesUnknownKeyStormAsync()
    {
        using var first = new IdentitySigningKey();
        using var second = new IdentitySigningKey();
        using var third = new IdentitySigningKey();
        await using var services = Services(first);
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        var handler = services.GetRequiredService<JwksTestHandler>();
        var clock = services.GetRequiredService<IdentityTestClock>();
        Assert.True((await verifier.VerifyAsync(first.Token(clock.Now))).IsSuccess);
        handler.Body = first.Jwks(second);
        Assert.True((await verifier.VerifyAsync(second.Token(clock.Now))).IsSuccess);
        Assert.Equal(2, handler.Calls);
        handler.Body = first.Jwks(second, third);
        var token = third.Token(clock.Now);
        var storm = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => verifier.VerifyAsync(token)));
        Assert.All(storm, result => Assert.True(result.IsFailure));
        Assert.Equal(2, handler.Calls);
        clock.Now = clock.Now.AddMinutes(1);
        Assert.True((await verifier.VerifyAsync(token)).IsSuccess);
        Assert.Equal(3, handler.Calls);
    }

    /// <summary>
    /// Проверяет обязательное обновление истёкшего кэша и паузу после сбоя без обхода проверки подписи.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после восстановления JWKS.</returns>
    [Fact]
    public async Task ExpiredCacheFailsClosedAndBacksOffAfterNetworkFailureAsync()
    {
        using var key = new IdentitySigningKey();
        await using var services = Services(key);
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        var handler = services.GetRequiredService<JwksTestHandler>();
        var clock = services.GetRequiredService<IdentityTestClock>();
        Assert.True((await verifier.VerifyAsync(key.Token(clock.Now))).IsSuccess);
        clock.Now = clock.Now.AddMinutes(11);
        handler.Fail = true;
        var token = key.Token(clock.Now);
        Assert.True((await verifier.VerifyAsync(token)).IsFailure);
        Assert.True((await verifier.VerifyAsync(token)).IsFailure);
        Assert.Equal(2, handler.Calls);
        handler.Fail = false;
        clock.Now = clock.Now.AddSeconds(5);
        Assert.True((await verifier.VerifyAsync(token)).IsSuccess);
        Assert.Equal(3, handler.Calls);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => verifier.VerifyAsync(token, cancellation.Token));
    }

    /// <summary>
    /// Проверяет, что настроенная аудитория обязательна и не заменяется произвольным значением токена.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки аудитории.</returns>
    [Fact]
    public async Task ValidatesExplicitAudienceAsync()
    {
        using var key = new IdentitySigningKey();
        await using var services = Services(key, "catalog");
        var now = services.GetRequiredService<IdentityTestClock>().Now;
        var verifier = services.GetRequiredService<IAccessTokenVerifier>();
        Assert.True((await verifier.VerifyAsync(key.Token(now, audience: "catalog"))).IsSuccess);
        Assert.True((await verifier.VerifyAsync(key.Token(now))).IsFailure);
        Assert.True((await verifier.VerifyAsync(key.Token(now, audience: "other"))).IsFailure);
    }

    /// <summary>
    /// Проверяет повреждённые, неоднозначные и неподходящие ключи JWKS с ограничением повторной загрузки.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после проверки безопасных отказов JWKS.</returns>
    [Fact]
    public async Task RejectsMalformedAndAmbiguousKeySetsWithoutFetchAmplificationAsync()
    {
        using var key = new IdentitySigningKey();
        var malformedModulus = JsonNode.Parse(key.Jwks())!;
        malformedModulus["keys"]![0]!["n"] = "!";
        var signingOnly = JsonNode.Parse(key.Jwks())!;
        signingOnly["keys"]![0]!["key_ops"] = new JsonArray("sign");
        var encryptedUse = JsonNode.Parse(key.Jwks())!;
        encryptedUse["keys"]![0]!["use"] = "enc";
        foreach (var body in new[]
                 {
                     "not-json", "{\"keys\":[]}", key.Jwks(key), malformedModulus.ToJsonString(),
                     signingOnly.ToJsonString(), encryptedUse.ToJsonString()
                 })
        {
            await using var services = Services(key);
            var transport = services.GetRequiredService<JwksTestHandler>();
            transport.Body = body;
            var verifier = services.GetRequiredService<IAccessTokenVerifier>();
            var token = key.Token(services.GetRequiredService<IdentityTestClock>().Now);
            Assert.True((await verifier.VerifyAsync(token)).IsFailure);
            Assert.True((await verifier.VerifyAsync(token)).IsFailure);
            Assert.Equal(1, transport.Calls);
        }
    }

    private ServiceProvider Services(IdentitySigningKey key, string? audience = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IdentityTestClock>();
        services.AddSingleton<TimeProvider>(provider => provider.GetRequiredService<IdentityTestClock>());
        services.AddSingleton<JwksTestHandler>(_ => new JwksTestHandler { Body = key.Jwks() });
        services.AddIdentityTokenVerification(options =>
        {
            options.BaseAddress = new Uri("https://identity.example/prefix/");
            options.Audience = audience;
        });
        services.AddHttpClient("IdentityJwks")
            .ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<JwksTestHandler>());
        return services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
    }
}

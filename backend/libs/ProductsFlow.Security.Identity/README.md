# ProductsFlow.Security.Identity — Верификация JWT (Keycloak OIDC и Identity JWKS)

Общая библиотека безопасности платформы ProductsFlow: не зависит от конкретных сервисов или ASP.NET Core. `IAccessTokenVerifier` регистрируется через DI (`DependencyInjection.cs`) и возвращает `Result<Guid, DomainError>` (или `VerifyDetailedAsync` с `AccessTokenVerification` для проверки `aud`/`azp`). Ошибки проверки никогда не содержат JWT, закрытых ключей и текста криптографических исключений.

## Режимы подключения

### 1. Keycloak OIDC (целевой режим в `Catalog`, `Order`, `Inventory`, `Identity`)

```csharp
services.AddKeycloakTokenVerification(
    authority: "https://sso.example.test/realms/productsflow",
    audience: "identity-api",
    allowLoopbackHttp: false);
```

- Загружает метаданные discovery (`/.well-known/openid-configuration`) и `jwks_uri` строго с доверенного HTTPS-адреса realm (`AllowLoopbackHttp = true` допускается только для loopback-тестов).
- Проверяет подпись RS256 (RSA >= 2048 бит), `iss`, `aud` (с поддержкой разных аудиторий, например `identity-api` и `identity-profile` + белый список `azp` в `Identity.Host.Api`), `typ = Bearer`, обязательные `exp`/`iat`/`jti`/`sub` и сопоставленный `pf_user_id`.

### 2. Legacy Identity JWKS (переходный режим)

```csharp
services.AddIdentityTokenVerification(options =>
{
    options.BaseAddress = new Uri(identityBaseUrl);
    options.Issuer = "identity-service";
});
```

- Загружает ключи только с `/.well-known/jwks.json` заданного сервера; URL из заголовка JWT (`jku`, `x5u`) игнорируются.
- По умолчанию (`Audience = null`) допускаются только токены без `aud`, как в исходной Python Identity.

## Безопасность, кэширование и ограничения

- Криптографическая проверка выполняется Microsoft IdentityModel через [`TokenValidationParameters`](https://learn.microsoft.com/en-us/dotnet/api/microsoft.identitymodel.tokens.tokenvalidationparameters) с нулевым допуском времени (`ClockSkew = Zero`).
- HTTP-редиректы и cookies отключены, таймаут по умолчанию 5 секунд, размер ответа ограничен 256 КБ. В кэше хранятся только публичные параметры RSA.
- Кэш ключей живёт 10 минут (`CacheLifetime`); неизвестный `kid` допускает внеочередное обновление не чаще 1 раза в минуту (`UnknownKeyRefreshInterval`); после сбоя загрузки действует пауза 5 секунд (`FailureBackoff`). Истёкший кэш при недоступном сервере не используется (fail-closed).
- Локальная проверка подписи не выполняет онлайн-проверку активности пользователя: прикладные правила роли и активности остаются ответственностью сервиса (например, `ProductAuthorizer` в `Catalog` или проверка в PostgreSQL в `Identity`).

## Проверка

```bash
dotnet test backend/tests/ProductsFlow.Security.Identity.Tests -c Release
```

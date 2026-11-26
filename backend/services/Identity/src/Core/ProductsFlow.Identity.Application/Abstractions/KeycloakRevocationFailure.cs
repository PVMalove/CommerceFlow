namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Результат неуспешного обращения к Keycloak Admin REST, безопасный для журнала и статуса операции.</summary>
public enum KeycloakRevocationFailure
{
    /// <summary>Доверенная связь с Keycloak ещё не подготовлена.</summary>
    BindingMissing,

    /// <summary>Realm или профиль в Keycloak не совпадает со связью.</summary>
    BindingMismatch,

    /// <summary>У service account отсутствует доступ или его credentials отклонены.</summary>
    AccessDenied,

    /// <summary>Keycloak недоступен, отказал во временной операции или вернул неподходящие данные.</summary>
    Unavailable
}

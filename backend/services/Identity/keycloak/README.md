# Realm ProductsFlow

[productsflow-realm.json](productsflow-realm.json) задаёт отдельные audiences `catalog-api`, `identity-api` и `identity-profile`. Realm выдаёт RS256 access token на 180 секунд. Браузерные клиенты используют Authorization Code + PKCE S256. Перед импортом замените демонстрационные redirect URI фактическими HTTPS-адресами. Проверьте, что issuer в OIDC discovery совпадает с `Keycloak__Authority` в Identity и Catalog, включая путь realm и отсутствие завершающего слеша.

Выдача профиля идёт через Standard Token Exchange V2. Конфиденциальный `catalog-api` имеет отдельный optional scope `identity-profile`. Получите его генерируемый секрет через административный контур Keycloak и передайте через Secret. Профильный JWT получает `azp=catalog-api`. Exchange не выдаёт refresh token. У браузерных клиентов разные аудитории и нет доступа к scope профиля.

`pf_user_id` связывает Keycloak-пользователя с существующим UUID в PostgreSQL. Атрибут управляется только администраторами. Назначайте UUID при доверенном provisioning и проверяйте уникальность связи `(issuer, sub)` с профилем. Обычный пользователь не должен иметь возможность изменить этот атрибут через профили, регистрацию, federation mapper или токен exchange. UUID субъектов Keycloak и UUID профилей могут различаться. Email и роли Keycloak не используются для поиска доменного пользователя или административного допуска.

Для Helm Catalog установите `config.keycloakAuthority`, `config.identityBaseAddress` и `secrets.keycloakClientSecretName`. Прямые манифесты Kubernetes читают `authority` и `client-secret` из Secret `catalog-keycloak`. При включённом NetworkPolicy откройте egress к фактическим портам HTTPS Keycloak и Identity. Используйте существующий доверенный CA для внутренних соединений.

Переход на новый realm требует подготовки привязок пользователей, клиентских scopes, выпуска токенов для новых аудиторий и миграций Identity 005–007. Realm-файл предназначен для импорта в новый realm. Изменяйте настройки действующего realm контролируемо через административный контур.

[Keycloak OIDC](https://www.keycloak.org/securing-apps/oidc-layers) · [Standard Token Exchange](https://www.keycloak.org/securing-apps/token-exchange) · [Keycloak User Profile](https://www.keycloak.org/docs/latest/server_admin/#user-profile)


## Отзыв при деактивации

Realm содержит отдельный конфиденциальный клиент `identity-revocation`. Назначьте его service account роль `realm-management/manage-users` и добавьте эту роль в scope mapping клиента. Это разрешение покрывает отключение пользователя, logout и удаление offline-сессий. Worker запрашивает scope `kc-admin-api`. В Keycloak 26.8 он добавляет в JWT URL Admin REST своего realm в качестве аудитории. Подключайте этот scope только к `identity-revocation` и передавайте его секрет только Identity Worker. [Проверка scope и аудитории Admin REST в Keycloak 26.8.2](https://github.com/keycloak/keycloak/blob/26.8.2/services/src/main/java/org/keycloak/services/resources/admin/AdminRoot.java#L213-L232)

Worker принимает точный HTTPS `Keycloak__Authority`, `Keycloak__RevocationClientId` и секрет `Keycloak__RevocationClientSecret`. Субъект для отзыва берётся из `identity_keycloak_links`. Административный контур создаёт строки `(user_id, issuer, subject)` по проверенной карте пользователей. Worker дополнительно сверяет `pf_user_id` по ответу Admin REST и не изменяет чужой профиль при несовпадении. Для уже начатой операции выбранная привязка фиксируется. Исправление неверной зафиксированной привязки требует административной сверки.

При отсутствующих настройках или HTTP issuer ветвь Keycloak возвращает `access_denied` без сетевого вызова. Identity Worker продолжает обмен с Catalog. После исправления конфигурации перезапустите worker, чтобы он продолжил ожидающие операции.

Worker выполняет `enabled=false` до logout, затем удаляет offline-сессии по привязкам из Admin REST. Он завершает операцию Identity после подтверждения Keycloak и барьера Catalog. Не включайте профиль Keycloak в обход отдельной процедуры реактивации. [Keycloak Admin REST API](https://www.keycloak.org/docs-api/latest/rest-api/index.html)

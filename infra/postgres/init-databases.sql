-- Автоматическое создание изолированных БД PostgreSQL (Database-per-Service)
-- Выполняется один раз при инициализации чистого тома postgres_data.
CREATE DATABASE identity;
CREATE DATABASE catalog_read;
CREATE DATABASE orders;
CREATE DATABASE order_saga;
CREATE DATABASE inventory;
CREATE DATABASE support;
CREATE DATABASE keycloak;

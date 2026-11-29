-- DEPRECATED: больше не монтируется в docker-compose.infra.yml.
-- Каждый микросервис теперь работает в собственном изолированном контейнере PostgreSQL 18
-- (identity-db, catalog-db, order-db, order-saga-db, inventory-db, support-db, keycloak-db)
-- с отдельным томом и автоматическим созданием БД через POSTGRES_DB.
CREATE DATABASE identity;
CREATE DATABASE catalog_read;
CREATE DATABASE orders;
CREATE DATABASE order_saga;
CREATE DATABASE inventory;
CREATE DATABASE support;
CREATE DATABASE keycloak;

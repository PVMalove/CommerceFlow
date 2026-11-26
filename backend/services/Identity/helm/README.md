# Helm-чарт и ArgoCD для микросервиса Identity

Чарт `helm/identity/` разворачивает 4 изолированных процесса (`migrator` как ArgoCD `PreSync` Job, `api`, `outbox-worker`, `keycloak-worker`) со строгим разделением секретов между ними.

```bash
helm lint backend/services/Identity/helm/identity -f backend/services/Identity/helm/identity/values.yaml -f backend/services/Identity/helm/identity/values-dev.yaml
helm lint backend/services/Identity/helm/identity -f backend/services/Identity/helm/identity/values.yaml -f backend/services/Identity/helm/identity/values-prod.yaml
```

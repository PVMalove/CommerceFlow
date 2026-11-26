# Helm и ArgoCD для Inventory

Чарт `helm/inventory/` управляет развёртыванием всех **5 хостов `Inventory`** (`api`, `migrator` PreSync Job, `saga-worker`, `outbox-worker`, `readmodel-worker`) с конвертацией `global.gcHeapHardLimitPercent` (75 → `0x4B`).

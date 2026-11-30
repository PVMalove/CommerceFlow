// =============================================================================
// ProductsFlow — Jenkins Job DSL Seed Script
// Создаёт зеркальную структуру папок и пайплайнов под корнем `productsFlow/`:
//   productsFlow/
//     ├── platform/
//     │   ├── full-stand-k6
//     │   ├── k6-loadtest
//     │   └── k8s-deploy
//     ├── infra/
//     │   ├── infra
//     │   └── observability
//     └── services/
//         ├── identity
//         ├── catalog
//         ├── order
//         ├── inventory
//         ├── support
//         └── storefront
// =============================================================================

def repoUrl    = System.getenv('PRODUCTSFLOW_GIT_URL') ?: '/workspace/productsflow'
def repoBranch = System.getenv('PRODUCTSFLOW_GIT_BRANCH') ?: 'main'
def isLocalWs  = (repoUrl == '/workspace/productsflow')

def attachPipeline = { job, String scriptRelPath ->
    if (isLocalWs && new File("/workspace/productsflow/${scriptRelPath}").exists()) {
        job.definition {
            cps {
                script(new File("/workspace/productsflow/${scriptRelPath}").getText('UTF-8'))
                sandbox(true)
            }
        }
    } else {
        job.definition {
            cpsScm {
                scm {
                    git {
                        remote { url(repoUrl) }
                        branch("*/${repoBranch}")
                    }
                }
                scriptPath(scriptRelPath)
                lightweight(true)
            }
        }
    }
}

folder('productsFlow') {
    displayName('productsFlow')
    description('Корневая папка CI/CD платформы ProductsFlow (зеркало групп Docker Compose и Kubernetes Namespaces).')
}

folder('productsFlow/platform') {
    displayName('platform')
    description('Платформенные пайплайны: полный CI-стенд, быстрый запуск k6 и групповой деплой в Kubernetes.')
}

folder('productsFlow/infra') {
    displayName('infra')
    description('Инфраструктурные группы: infra (брокеры, кэш, поиск, S3) и observability (LGTM).')
}

folder('productsFlow/services') {
    displayName('services')
    description('Доменные микросервисы и внешний BFF-периметр (каждый управляется независимо).')
}

def fullStandJob = pipelineJob('productsFlow/platform/full-stand-k6') {
    displayName('full-stand-k6')
    description('Полный CI: сборка .NET 10, unit/arch тесты, эфемерный тестовый стенд (TARGET_GROUPS) + readiness gate + k6 SLO Gate + автоуборка.')
    parameters {
        stringParam('TARGET_GROUPS', 'all', 'Группы: all или список через запятую (например: infra,observability,identity,catalog,storefront)')
        booleanParam('RUN_UNIT_TESTS', true, 'Запустить быстрые тесты .NET 10')
        booleanParam('BUILD_IMAGES', true, 'Собрать Docker-образы выбранных групп поочерёдно')
        booleanParam('RUN_LOAD_TEST', true, 'Запустить нагрузочный тест k6 (SLO Quality Gate)')
        choiceParam('K6_SCRIPT', ['storefront.js', 'catalog.js', 'order.js', 'inventory.js', 'identity.js', 'support.js'], 'Сценарий k6')
        stringParam('K6_VUS', '25', 'Количество виртуальных пользователей (VUs)')
        stringParam('K6_DURATION', '2m', 'Длительность теста k6')
        stringParam('IMAGE_TAG', 'local', 'Тег Docker-образов')
    }
}
attachPipeline(fullStandJob, 'deploy/jenkins/pipelines/Jenkinsfile.platform-stand')

def k6Job = pipelineJob('productsFlow/platform/k6-loadtest') {
    displayName('k6-loadtest')
    description('Быстрый запуск нагрузочного теста k6 (--rm) против уже работающего DEV или TEST стенда с экспортом метрик в Grafana и архивацией отчёта JSON.')
    parameters {
        choiceParam('TARGET_ENV', ['dev', 'test'], 'Стенд-цель: dev (productsflow-net) или test (productsflow-test-net)')
        choiceParam('K6_SCRIPT', ['storefront.js', 'catalog.js', 'order.js', 'inventory.js', 'identity.js', 'support.js'], 'Сценарий k6')
        stringParam('K6_VUS', '25', 'Количество виртуальных пользователей (VUs)')
        stringParam('K6_DURATION', '1m', 'Длительность теста (30s, 1m, 2m, 5m)')
        stringParam('K6_BASE_URL', '', 'Опциональный BASE_URL (пусто = автовыбор по скрипту)')
    }
}
attachPipeline(k6Job, 'deploy/jenkins/pipelines/Jenkinsfile.k6-loadtest')

def k8sJob = pipelineJob('productsFlow/platform/k8s-deploy') {
    displayName('k8s-deploy')
    description('Групповой деплой в Kubernetes Namespaces (productsflow-<group>) через Kustomize или Helm.')
    parameters {
        choiceParam('TARGET_ENV', ['dev', 'test', 'prod'], 'Целевое окружение кластера')
        choiceParam('DEPLOY_ENGINE', ['helm', 'kustomize'], 'Движок деплоя: Helm-чарты или Kustomize-группы')
        stringParam('TARGET_GROUPS', 'all', 'all или список через запятую')
        stringParam('IMAGE_TAG', 'local', 'Тег Docker-образов')
        booleanParam('DRY_RUN', true, 'Только проверка (dry-run) без изменения кластера')
    }
}
attachPipeline(k8sJob, 'deploy/jenkins/pipelines/Jenkinsfile.k8s-deploy')

['infra', 'observability'].each { groupName ->
    def gJob = pipelineJob("productsFlow/infra/${groupName}") {
        displayName(groupName)
        description("Управление группой productsflow-${groupName} (check / up / init / restart / down).")
        parameters {
            choiceParam('GROUP', [groupName], 'Целевая группа')
            choiceParam('TARGET_ENV', ['dev', 'test', 'prod'], 'Окружение')
            choiceParam('ACTION', ['check', 'up', 'restart', 'down'], 'Операция')
            booleanParam('RUN_TESTS', false, 'Запустить тесты .NET')
            booleanParam('BUILD_IMAGES', false, 'Пересобрать образы')
            stringParam('IMAGE_TAG', 'local', 'Тег Docker-образов')
        }
    }
    attachPipeline(gJob, 'deploy/jenkins/pipelines/Jenkinsfile.group')
}

['identity', 'catalog', 'order', 'inventory', 'support', 'storefront'].each { groupName ->
    def sJob = pipelineJob("productsFlow/services/${groupName}") {
        displayName(groupName)
        description("Независимая сборка, тестирование, миграция (--rm) и выкатка группы productsflow-${groupName}.")
        parameters {
            choiceParam('GROUP', [groupName], 'Целевая группа микросервиса')
            choiceParam('TARGET_ENV', ['dev', 'test', 'prod'], 'Окружение')
            choiceParam('ACTION', ['check', 'up', 'up-apis', 'migrate', 'restart', 'down'], 'Операция')
            booleanParam('RUN_TESTS', true, 'Запустить быстрые .NET-тесты группы')
            booleanParam('BUILD_IMAGES', false, 'Пересобрать Docker-образы группы')
            stringParam('IMAGE_TAG', 'local', 'Тег Docker-образов')
        }
    }
    attachPipeline(sJob, 'deploy/jenkins/pipelines/Jenkinsfile.group')
}

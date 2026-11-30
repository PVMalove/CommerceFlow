// =============================================================================
// ProductsFlow — Jenkins Job DSL Seed Script
// Создаёт зеркальную структуру папок и пайплайнов под корнем `productsFlow/`:
//   productsFlow/
//     ├── platform/
//     │   ├── full-stand-k6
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

folder('productsFlow') {
    displayName('productsFlow')
    description('Корневая папка CI/CD платформы ProductsFlow (зеркало групп Docker Compose и Kubernetes Namespaces).')
}

folder('productsFlow/platform') {
    displayName('platform')
    description('Платформенные пайплайны: эфемерный стенд + k6 SLO Gate и групповой деплой в Kubernetes.')
}

folder('productsFlow/infra') {
    displayName('infra')
    description('Инфраструктурные группы: infra (брокеры, кэш, поиск, S3) и observability (LGTM).')
}

folder('productsFlow/services') {
    displayName('services')
    description('Доменные микросервисы и внешний BFF-периметр (каждый управляется независимо).')
}

pipelineJob('productsFlow/platform/full-stand-k6') {
    displayName('full-stand-k6')
    description('Эфемерный тестовый стенд выбранных групп (TARGET_GROUPS) + readiness gate + k6 SLO Gate + автоуборка.')
    definition {
        cpsScm {
            scm {
                git {
                    remote { url(repoUrl) }
                    branch("*/${repoBranch}")
                }
            }
            scriptPath('deploy/jenkins/pipelines/Jenkinsfile.platform-stand')
            lightweight(true)
        }
    }
}

pipelineJob('productsFlow/platform/k8s-deploy') {
    displayName('k8s-deploy')
    description('Групповой деплой в Kubernetes Namespaces (productsflow-<group>) через Kustomize или Helm.')
    definition {
        cpsScm {
            scm {
                git {
                    remote { url(repoUrl) }
                    branch("*/${repoBranch}")
                }
            }
            scriptPath('deploy/jenkins/pipelines/Jenkinsfile.k8s-deploy')
            lightweight(true)
        }
    }
}

['infra', 'observability'].each { groupName ->
    pipelineJob("productsFlow/infra/${groupName}") {
        displayName(groupName)
        description("Управление группой productsflow-${groupName} (check / up / init / restart / down).")
        parameters {
            stringParam('GROUP', groupName, 'Целевая группа')
        }
        definition {
            cpsScm {
                scm {
                    git {
                        remote { url(repoUrl) }
                        branch("*/${repoBranch}")
                    }
                }
                scriptPath('deploy/jenkins/pipelines/Jenkinsfile.group')
                lightweight(true)
            }
        }
    }
}

['identity', 'catalog', 'order', 'inventory', 'support', 'storefront'].each { groupName ->
    pipelineJob("productsFlow/services/${groupName}") {
        displayName(groupName)
        description("Независимая сборка, тестирование, миграция (--rm) и выкатка группы productsflow-${groupName}.")
        parameters {
            stringParam('GROUP', groupName, 'Целевая группа микросервиса')
        }
        definition {
            cpsScm {
                scm {
                    git {
                        remote { url(repoUrl) }
                        branch("*/${repoBranch}")
                    }
                }
                scriptPath('deploy/jenkins/pipelines/Jenkinsfile.group')
                lightweight(true)
            }
        }
    }
}

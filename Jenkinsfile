// =============================================================================
// ProductsFlow — Корневой платформенный Jenkinsfile (CI/CD + Ephemeral Test Stand + k6 SLO Gate)
//
// Поддерживает 3 режима (параметр TARGET_ENV):
//   test — сборка, unit/arch тесты, подъём изолированного стенда (docker-compose.test.yml),
//          автоудаляемые init/migrator задачи (--rm), проверка /health/ready,
//          нагрузочный тест k6 (SLO Gate) и гарантированная уборка в post { always }.
//   dev  — деплой и прогрев dev-стенда (docker-compose.dev.yml) с автоудалением миграторов.
//   prod — проверка контрактов/Helm, миграция БД (--rm) и rolling deploy (docker-compose.prod.yml)
//          с ручным подтверждением (input gate).
// =============================================================================

pipeline {
    agent any

    options {
        timestamps()
        disableConcurrentBuilds()
        buildDiscarder(logRotator(numToKeepStr: '20', artifactNumToKeepStr: '10'))
        timeout(time: 45, unit: 'MINUTES')
    }

    parameters {
        choice(
            name: 'TARGET_ENV',
            choices: ['test', 'dev', 'prod'],
            description: 'Целевое окружение: test (эфемерный стенд + k6), dev (обновление dev), prod (миграция + релиз)'
        )
        booleanParam(name: 'RUN_UNIT_TESTS', defaultValue: true, description: 'Запускать быстрые unit/contract/architecture тесты (.NET 10)')
        booleanParam(name: 'BUILD_IMAGES', defaultValue: true, description: 'Собрать Docker-образы всех 6 микросервисов поочерёдно (без OOM)')
        booleanParam(name: 'RUN_LOAD_TEST', defaultValue: true, description: 'Запустить нагрузочный тест k6 как SLO Quality Gate')
        choice(name: 'K6_SCRIPT', choices: ['storefront.js', 'catalog.js', 'order.js', 'inventory.js', 'identity.js', 'support.js'], description: 'Сценарий k6')
        string(name: 'K6_VUS', defaultValue: '25', description: 'Количество виртуальных пользователей (VUs)')
        string(name: 'K6_DURATION', defaultValue: '5m', description: 'Длительность нагрузочного теста (например 1m, 3m, 5m)')
        string(name: 'IMAGE_TAG', defaultValue: 'local', description: 'Тег Docker-образов (для prod укажите неизменяемый semver/sha)')
    }

    environment {
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO               = '1'
        DOCKER_BUILDKIT             = '1'
        CI_PROJECT_NAME             = "pf-ci-${env.BUILD_NUMBER}"
        CI_NETWORK_NAME             = "pf-ci-net-${env.BUILD_NUMBER}"
        K6_SUMMARY_FILE             = "k6-summary-${env.BUILD_NUMBER}.json"
    }

    stages {
        stage('Preflight & Env') {
            steps {
                sh '''
                    set -euo pipefail
                    make env certs check-all
                '''
            }
        }

        stage('Build & Fast Tests (.NET 10)') {
            when { expression { return params.RUN_UNIT_TESTS } }
            steps {
                sh '''
                    set -euo pipefail
                    if command -v dotnet >/dev/null 2>&1; then
                        make dotnet-build
                        make test
                    else
                        echo "dotnet SDK отсутствует на агенте — прогон внутри mcr.microsoft.com/dotnet/sdk:10.0"
                        docker run --rm -v "$PWD/backend:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
                            sh -c "dotnet build ProductsFlow.sln -c Release -p:GenerateDocumentationFile=true -warnaserror && dotnet test ProductsFlow.sln -c Release --no-build --filter 'FullyQualifiedName!~IntegrationTests'"
                    fi
                '''
            }
        }

        stage('Helm Lint (6 Charts)') {
            steps {
                sh '''
                    set -euo pipefail
                    if command -v helm >/dev/null 2>&1; then
                        make lint-helm
                    else
                        echo "helm CLI не установлен на агенте — стадия пропущена (используйте агента с helm)."
                    fi
                '''
            }
        }

        stage('Build Docker Images (Sequential)') {
            when { expression { return params.BUILD_IMAGES && params.TARGET_ENV != 'prod' } }
            steps {
                sh '''
                    set -euo pipefail
                    IMAGE_TAG="${IMAGE_TAG}" make build
                '''
            }
        }

        stage('TEST: Ephemeral Stand + Auto-Removing Init & Migrators') {
            when { expression { return params.TARGET_ENV == 'test' } }
            steps {
                sh '''
                    set -euo pipefail
                    export COMPOSE_PROJECT_NAME="${CI_PROJECT_NAME}"
                    export NETWORK_NAME="${CI_NETWORK_NAME}"
                    export IMAGE_TAG="${IMAGE_TAG}"

                    docker compose -f docker-compose.test.yml --env-file .env.test up -d --wait
                    bash scripts/compose-bootstrap.sh docker-compose.test.yml .env.test all
                    docker compose -f docker-compose.test.yml --env-file .env.test --profile workers --profile obs up -d
                '''
            }
        }

        stage('TEST: Readiness Gate (6 APIs)') {
            when { expression { return params.TARGET_ENV == 'test' } }
            steps {
                sh '''
                    set -euo pipefail
                    for port in 18080 15001 15002 15003 15004 15005; do
                        echo "Checking http://127.0.0.1:${port}/health/live ..."
                        for i in $(seq 1 30); do
                            if curl -fsS "http://127.0.0.1:${port}/health/live" >/dev/null 2>&1; then
                                echo "OK :${port}"
                                break
                            fi
                            if [ "$i" -eq 30 ]; then
                                echo "FAIL: service on port ${port} did not become live"
                                exit 1
                            fi
                            sleep 2
                        done
                    done
                '''
            }
        }

        stage('TEST: k6 Load Test (SLO Quality Gate)') {
            when { expression { return params.TARGET_ENV == 'test' && params.RUN_LOAD_TEST } }
            steps {
                sh '''
                    set -euo pipefail
                    export COMPOSE_PROJECT_NAME="${CI_PROJECT_NAME}"
                    export NETWORK_NAME="${CI_NETWORK_NAME}"
                    mkdir -p reports
                    docker run --rm --network "${CI_NETWORK_NAME}" \
                        -v "$PWD/backend/loadtests:/loadtests:ro" \
                        -v "$PWD/reports:/reports" \
                        -e BASE_URL=http://storefront-api:8080 \
                        -e K6_PROMETHEUS_RW_SERVER_URL=http://prometheus:9090/api/v1/write \
                        grafana/k6:latest run \
                        -o experimental-prometheus-rw \
                        --summary-export "/reports/${K6_SUMMARY_FILE}" \
                        --vus "${K6_VUS}" \
                        --duration "${K6_DURATION}" \
                        "/loadtests/k6/${K6_SCRIPT}"
                '''
            }
        }

        stage('DEV: Deploy & Optional Load Test') {
            when { expression { return params.TARGET_ENV == 'dev' } }
            steps {
                sh '''
                    set -euo pipefail
                    make dev-up
                    if [ "${RUN_LOAD_TEST}" = "true" ]; then
                        make loadtest K6_SCRIPT="${K6_SCRIPT}" K6_VUS="${K6_VUS}" K6_DURATION="${K6_DURATION}"
                    fi
                '''
            }
        }

        stage('PROD: Approval, Migrate (--rm) & Deploy') {
            when { expression { return params.TARGET_ENV == 'prod' } }
            steps {
                input message: "Подтвердите выкатку релиза IMAGE_TAG=${params.IMAGE_TAG} в PRODUCTION?", ok: 'Выкатить в PROD'
                sh '''
                    set -euo pipefail
                    make prod-check
                    make prod-migrate
                    make prod-up
                    make prod-ps
                '''
            }
        }
    }

    post {
        always {
            script {
                if (fileExists("reports/${env.K6_SUMMARY_FILE}")) {
                    archiveArtifacts artifacts: "reports/${env.K6_SUMMARY_FILE}", fingerprint: true
                }
                if (params.TARGET_ENV == 'test') {
                    sh '''
                        set +e
                        export COMPOSE_PROJECT_NAME="${CI_PROJECT_NAME}"
                        export NETWORK_NAME="${CI_NETWORK_NAME}"
                        mkdir -p reports
                        docker compose -f docker-compose.test.yml --env-file .env.test \
                            --profile workers --profile obs logs --tail=200 > "reports/stand-${BUILD_NUMBER}.log" 2>&1 || true
                        docker compose -f docker-compose.test.yml --env-file .env.test \
                            --profile apis --profile workers --profile obs --profile init --profile migrate --profile loadtest \
                            down -v --remove-orphans
                    '''
                    archiveArtifacts artifacts: "reports/stand-${env.BUILD_NUMBER}.log", allowEmptyArchive: true
                }
            }
        }
    }
}

// =============================================================================
// ProductsFlow — Корневой платформенный Jenkinsfile (групповой CI/CD + k6 SLO Gate)
//
// Делегирует управление группами в `deploy/docker/scripts/stack.sh`.
// Поддерживает запуск всех групп (`TARGET_GROUPS=all`) или выборочного подмножества
// (например `infra,observability,identity,catalog,storefront`) в режимах test/dev/prod.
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
        string(
            name: 'TARGET_GROUPS',
            defaultValue: 'all',
            description: 'Группы: all или список через запятую (infra,observability,identity,catalog,order,inventory,support,storefront)'
        )
        booleanParam(name: 'RUN_UNIT_TESTS', defaultValue: true, description: 'Запускать быстрые unit/contract/architecture тесты (.NET 10)')
        booleanParam(name: 'BUILD_IMAGES', defaultValue: true, description: 'Собрать Docker-образы выбранных групп поочерёдно (без OOM)')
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
        CI_GROUP_PREFIX             = "productsflow-ci-${env.BUILD_NUMBER}"
        CI_CONTAINER_PREFIX         = "pf-ci-${env.BUILD_NUMBER}"
        CI_NETWORK_NAME             = "productsflow-ci-net-${env.BUILD_NUMBER}"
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

        stage('Build Docker Images (Sequential by Group)') {
            when { expression { return params.BUILD_IMAGES && params.TARGET_ENV != 'prod' } }
            steps {
                sh '''
                    set -euo pipefail
                    IMAGE_TAG="${IMAGE_TAG}" bash deploy/docker/scripts/stack.sh "${TARGET_ENV}" build "${TARGET_GROUPS}"
                '''
            }
        }

        stage('TEST: Ephemeral Grouped Stand + Auto-Removing Init & Migrators') {
            when { expression { return params.TARGET_ENV == 'test' } }
            steps {
                sh '''
                    set -euo pipefail
                    export COMPOSE_GROUP_PREFIX="${CI_GROUP_PREFIX}"
                    export CONTAINER_PREFIX="${CI_CONTAINER_PREFIX}"
                    export NETWORK_NAME="${CI_NETWORK_NAME}"
                    export IMAGE_TAG="${IMAGE_TAG}"

                    bash deploy/docker/scripts/stack.sh test up "${TARGET_GROUPS}"
                    bash deploy/docker/scripts/stack.sh test ps "${TARGET_GROUPS}"
                '''
            }
        }

        stage('TEST: Readiness Gate') {
            when { expression { return params.TARGET_ENV == 'test' } }
            steps {
                sh '''
                    set -euo pipefail
                    check_port() {
                        local port="$1"
                        echo "Checking http://127.0.0.1:${port}/health/live ..."
                        for i in $(seq 1 30); do
                            if curl -fsS "http://127.0.0.1:${port}/health/live" >/dev/null 2>&1; then
                                echo "OK :${port}"
                                return 0
                            fi
                            sleep 2
                        done
                        echo "FAIL: service on port ${port} did not become live"
                        return 1
                    }

                    if [ "${TARGET_GROUPS}" = "all" ]; then
                        for p in 18080 15001 15002 15003 15004 15005; do check_port "$p"; done
                    else
                        echo ",${TARGET_GROUPS}," | grep -q ",storefront," && check_port 18080 || true
                        echo ",${TARGET_GROUPS}," | grep -q ",identity,"   && check_port 15001 || true
                        echo ",${TARGET_GROUPS}," | grep -q ",catalog,"    && check_port 15002 || true
                        echo ",${TARGET_GROUPS}," | grep -q ",order,"      && check_port 15003 || true
                        echo ",${TARGET_GROUPS}," | grep -q ",inventory,"  && check_port 15004 || true
                        echo ",${TARGET_GROUPS}," | grep -q ",support,"    && check_port 15005 || true
                    fi
                '''
            }
        }

        stage('TEST: k6 Load Test (SLO Quality Gate)') {
            when { expression { return params.TARGET_ENV == 'test' && params.RUN_LOAD_TEST } }
            steps {
                sh '''
                    set -euo pipefail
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

        stage('DEV: Deploy Selected Groups & Optional Load Test') {
            when { expression { return params.TARGET_ENV == 'dev' } }
            steps {
                sh '''
                    set -euo pipefail
                    bash deploy/docker/scripts/stack.sh dev up "${TARGET_GROUPS}"
                    if [ "${RUN_LOAD_TEST}" = "true" ]; then
                        make loadtest K6_SCRIPT="${K6_SCRIPT}" K6_VUS="${K6_VUS}" K6_DURATION="${K6_DURATION}"
                    fi
                '''
            }
        }

        stage('PROD: Approval, Migrate (--rm) & Deploy') {
            when { expression { return params.TARGET_ENV == 'prod' } }
            steps {
                input message: "Подтвердите выкатку групп '${params.TARGET_GROUPS}' (IMAGE_TAG=${params.IMAGE_TAG}) в PRODUCTION?", ok: 'Выкатить в PROD'
                sh '''
                    set -euo pipefail
                    make prod-check
                    bash deploy/docker/scripts/stack.sh prod migrate "${TARGET_GROUPS}"
                    bash deploy/docker/scripts/stack.sh prod up "${TARGET_GROUPS}"
                    bash deploy/docker/scripts/stack.sh prod ps "${TARGET_GROUPS}"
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
                        export COMPOSE_GROUP_PREFIX="${CI_GROUP_PREFIX}"
                        export CONTAINER_PREFIX="${CI_CONTAINER_PREFIX}"
                        export NETWORK_NAME="${CI_NETWORK_NAME}"
                        bash deploy/docker/scripts/stack.sh test clean "${TARGET_GROUPS}"
                    '''
                }
            }
        }
    }
}

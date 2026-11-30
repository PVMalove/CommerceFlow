# ==============================================================================
# ProductsFlow — Образ Jenkins Controller с Docker CLI, Compose v2, Make и OpenSSL
# Позволяет запускать корневой Jenkinsfile, стенды (dev/test/prod) и k6 прямо из Jenkins!
# ==============================================================================
FROM jenkins/jenkins:lts-jdk21

USER root

RUN apt-get update && apt-get install -y --no-install-recommends \
      ca-certificates \
      curl \
      gnupg \
      make \
      openssl \
      git \
      jq \
  && install -m 0755 -d /etc/apt/keyrings \
  && curl -fsSL https://download.docker.com/linux/debian/gpg | gpg --dearmor -o /etc/apt/keyrings/docker.gpg \
  && chmod a+r /etc/apt/keyrings/docker.gpg \
  && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.gpg] https://download.docker.com/linux/debian $(. /etc/os-release && echo "$VERSION_CODENAME") stable" \
      > /etc/apt/sources.list.d/docker.list \
  && apt-get update && apt-get install -y --no-install-recommends \
      docker-ce-cli \
      docker-compose-plugin \
  && rm -rf /var/lib/apt/lists/*

# Устанавливаем плагины для визуального Pipeline Graph View, Stage View, цветных логов, Git, JUnit и JCasC
RUN jenkins-plugin-cli --plugins \
      workflow-aggregator \
      pipeline-graph-view \
      pipeline-stage-view \
      ansicolor \
      antisamy-markup-formatter \
      simple-theme-plugin \
      git \
      credentials-binding \
      timestamper \
      junit \
      configuration-as-code \
      job-dsl \
      dark-theme

# Остаёмся в группе docker при пробросе /var/run/docker.sock (GID пробрасывается через group_add в compose)
USER jenkins

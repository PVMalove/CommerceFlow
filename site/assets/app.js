(function () {
  const CHAPTERS = [
    { id: "index", href: "index.html", title: "1. Обзор и карта платформы", tags: "архитектура сервисы storefront catalog order inventory identity support payment" },
    { id: "architecture", href: "architecture.html", title: "2. Чистая архитектура и Bulkhead", tags: "clean architecture dependency inversion bulkhead hosts di validateonbuild sealed" },
    { id: "ddd-cqrs-es", href: "ddd-cqrs-es.html", title: "3. DDD, CQRS, Event Sourcing", tags: "aggregates value objects domainerror scrutor decorators eventstore polyglot cursor pagination" },
    { id: "messaging-sagas", href: "messaging-sagas.html", title: "4. Outbox, Inbox, Саги, Kafka/RMQ", tags: "transactional outbox skip locked masstransit saga compensation kafka rabbitmq telegram webhook" },
    { id: "storefront-auth", href: "storefront-auth.html", title: "5. Storefront, gRPC и Keycloak", tags: "bff storefront web ios oidc pkce csrf aes-256-gcm token exchange v2 grpc rich status checkout v2 idempotency" },
    { id: "highload-p0-p4", href: "highload-p0-p4.html", title: "6. Highload P0–P4: Кэш, БД, GC", tags: "circuit breaker retry budget forwardedheaders rate limiting listen notify read replica retention pruning datas gc" },
    { id: "observability-devops", href: "observability-devops.html", title: "7. Observability, Docker, Helm, CI", tags: "opentelemetry prometheus grafana red use slo dockerfile kubernetes hpa pdb topologyspreadconstraints argocd jenkins k6" },
    { id: "testing-practice", href: "testing-practice.html", title: "8. Тестирование и Практикум", tags: "xunit architecture guardrails testcontainers postgresql redis integration tests k6 quiz задачи" }
  ];

  const SEARCH_INDEX = [
    { title: "Карта 6 микросервисов и 11 библиотек", href: "index.html#services", desc: "Storefront, Catalog, Order, Inventory, Identity, Support и общие libs/" },
    { title: "Схема всей системы ProductsFlow", href: "index.html#topology", desc: "Web/iOS → Ingress → Storefront → gRPC h2c → сервисы → БД и брокеры" },
    { title: "3-зонная структура (Core / Infrastructure / Hosts)", href: "architecture.html#zones", desc: "Жёсткие правила Dependency Inversion и запрет ссылок между сервисами" },
    { title: "Bulkhead-изоляция хостов (API vs Workers vs Migrator)", href: "architecture.html#bulkhead", desc: "Отдельный ThreadPool, GC и HPA для каждого типа нагрузки" },
    { title: "DI ValidateOnBuild + ValidateScopes и sealed JIT", href: "architecture.html#di", desc: "Fail-fast проверка графа зависимостей и девиртуализация RyuJIT" },
    { title: "DDD: Агрегаты, Value Objects и DomainError", href: "ddd-cqrs-es.html#ddd", desc: "Railway-Oriented Programming с CSharpFunctionalExtensions вместо throw" },
    { title: "CQRS-пайплайн декораторов без MediatR (Scrutor)", href: "ddd-cqrs-es.html#cqrs", desc: "Logging → Metrics → Validation → Handler и Singleton FluentValidation" },
    { title: "Event Sourcing и Polyglot Persistence в Catalog", href: "ddd-cqrs-es.html#es", desc: "MS SQL Write ES → PostgreSQL Read-Model (Dapper) + OpenSearch + MinIO" },
    { title: "3-фазный Checkout вне транзакции БД", href: "ddd-cqrs-es.html#checkout-3phase", desc: "Почему сетевой вызов Catalog нельзя держать внутри PostgreSQL транзакции" },
    { title: "Keyset (курсорная) пагинация вместо OFFSET", href: "ddd-cqrs-es.html#cursor", desc: "Стабильная O(log N) витрина без деградации на глубоких страницах" },
    { title: "Transactional Outbox и Idempotent Inbox", href: "messaging-sagas.html#outbox", desc: "Решение проблемы Dual-Write через SKIP LOCKED / UPDLOCK READPAST" },
    { title: "Распределённая сага Order (MassTransit)", href: "messaging-sagas.html#saga", desc: "Reserve → Authorize → Allocate → Capture, точка невозврата и компенсации" },
    { title: "Kafka vs RabbitMQ в ProductsFlow", href: "messaging-sagas.html#brokers", desc: "Разделение доменных потоков, DLQ, retry-лестница и traceparent" },
    { title: "Telegram Webhook Queue (P2.2)", href: "messaging-sagas.html#webhook", desc: "Отказ от long-polling в пользу PostgreSQL-очереди и 2+ реплик" },
    { title: "Storefront API: /api/web/v1 и /api/ios/v1", href: "storefront-auth.html#channels", desc: "Cookie __Host-pf_session + CSRF/Origin vs Bearer JWT + azp" },
    { title: "Keycloak OIDC PKCE S256 и Standard Token Exchange V2", href: "storefront-auth.html#token-exchange", desc: "Изоляция аудиторий productsflow-bff → order-api → catalog-checkout" },
    { title: "gRPC Rich Error Model (google.rpc.Status)", href: "storefront-auth.html#grpc-errors", desc: "ErrorInfo + BadRequest в grpc-status-details-bin и безопасный перевод в HTTP" },
    { title: "Checkout v2: cart_version, HMAC и 7d/90d идемпотентность", href: "storefront-auth.html#checkout-v2", desc: "Защита от изменения цены, 7-дневный replay, 90-дневный recovery и компактизация" },
    { title: "AES-256-GCM шифрование Web-сессий в Redis и ротация ключей", href: "storefront-auth.html#redis-cipher", desc: "Fail-open публичный кэш витрины vs 503 для Web при живом iOS" },
    { title: "Circuit Breaker, 5% Retry Budget и Bulkhead Limiter", href: "highload-p0-p4.html#resilience", desc: "Защита от каскадных сбоев и retry storms" },
    { title: "Cross-pod инвалидация кэша через PostgreSQL LISTEN/NOTIFY (P3.2)", href: "highload-p0-p4.html#cache", desc: "Мгновенная синхронизация кэша Identity на всех подах Catalog" },
    { title: "Read-Replica R/W Split и явные пулы БД (P2.3 + P3.5)", href: "highload-p0-p4.html#db", desc: "Разделение primary и read-replica в Identity, Order и Support" },
    { title: "Proxy-aware ForwardedHeaders и дифференцированный Rate Limiting (P3.1 + P4.2)", href: "highload-p0-p4.html#ratelimit", desc: "Политики strict-write, search, upload, webhook" },
    { title: "Lock-free Retention/Pruning очередей и idempotency_keys (P4.1)", href: "highload-p0-p4.html#retention", desc: "Батчевая очистка без блокировок таблиц" },
    { title: "Настройка .NET 10 Server GC + DATAS (0x4B)", href: "highload-p0-p4.html#gc", desc: "Адаптивная куча в контейнерах Kubernetes без OOMKill" },
    { title: "OpenTelemetry, RED/USE метрики, PrometheusRule и Grafana", href: "observability-devops.html#otel", desc: "Единый SLO-дашборд и алертинг по P99/5xx/Circuit Breaker" },
    { title: "Helm, topologySpreadConstraints, HPA, PDB, NetworkPolicy и ArgoCD", href: "observability-devops.html#k8s", desc: "PreSync Migrator Job и Zero-downtime RollingUpdate" },
    { title: "Jenkins CI/CD и k6 нагрузочные SLO-гейты", href: "observability-devops.html#ci", desc: "Автоматические пороги P99 и проверки Helm" },
    { title: "Пирамида тестов, Architecture Guardrails и Testcontainers", href: "testing-practice.html#pyramid", desc: "461 быстрый тест без Docker + PostgreSQL 18 / Redis 8.2 контейнеры" },
    { title: "Интерактивный тест-квиз по архитектуре ProductsFlow", href: "testing-practice.html#quiz", desc: "10 практических вопросов уровня Middle+/Senior с разбором" }
  ];

  // Theme handling
  const html = document.documentElement;
  const savedTheme = localStorage.getItem("pf_academy_theme");
  if (savedTheme === "light" || savedTheme === "dark") {
    html.setAttribute("data-theme", savedTheme);
  }

  // Progress tracking
  const PROGRESS_KEY = "pf_academy_done_chapters";
  function getDoneSet() {
    try {
      return new Set(JSON.parse(localStorage.getItem(PROGRESS_KEY) || "[]"));
    } catch {
      return new Set();
    }
  }
  function saveDoneSet(set) {
    localStorage.setItem(PROGRESS_KEY, JSON.stringify([...set]));
  }

  function renderSidebar() {
    const currentId = document.body.dataset.page || "index";
    const done = getDoneSet();
    const sidebar = document.getElementById("sidebarNav");
    if (!sidebar) return;

    let htmlStr = '<div class="nav-section-title">Учебный курс ProductsFlow</div>';
    for (const ch of CHAPTERS) {
      const isActive = ch.id === currentId;
      const isDone = done.has(ch.id);
      htmlStr += `
        <a class="nav-link ${isActive ? "active" : ""} ${isDone ? "done" : ""}" href="${ch.href}">
          <span>${ch.title}</span>
          <span class="nav-check" title="${isDone ? "Глава изучена" : "Не отмечено"}">${isDone ? "✓" : ""}</span>
        </a>`;
    }

    const pct = Math.round((done.size / CHAPTERS.length) * 100);
    htmlStr += `
      <div class="progress-card">
        <div style="display:flex;justify-content:space-between;font-weight:700;">
          <span>Прогресс курса</span>
          <span>${done.size}/${CHAPTERS.length} (${pct}%)</span>
        </div>
        <div class="progress-bar-track"><div class="progress-bar-fill" style="width:${pct}%"></div></div>
        <div style="margin-top:10px;display:flex;gap:6px;">
          <button type="button" class="btn" id="markChapterBtn" style="width:100%;justify-content:center;font-size:12px;">
            ${done.has(currentId) ? "✓ Глава пройдена" : "Отметить главу пройденной"}
          </button>
        </div>
      </div>`;

    sidebar.innerHTML = htmlStr;

    const markBtn = document.getElementById("markChapterBtn");
    if (markBtn) {
      markBtn.addEventListener("click", () => {
        const set = getDoneSet();
        if (set.has(currentId)) set.delete(currentId);
        else set.add(currentId);
        saveDoneSet(set);
        renderSidebar();
      });
    }
  }

  function initTopbar() {
    const themeBtn = document.getElementById("themeToggle");
    if (themeBtn) {
      themeBtn.addEventListener("click", () => {
        const next = html.getAttribute("data-theme") === "light" ? "dark" : "light";
        html.setAttribute("data-theme", next);
        localStorage.setItem("pf_academy_theme", next);
      });
    }

    const menuBtn = document.getElementById("menuToggle");
    const sidebar = document.getElementById("sidebar");
    if (menuBtn && sidebar) {
      menuBtn.addEventListener("click", () => sidebar.classList.toggle("open"));
    }

    const input = document.getElementById("siteSearch");
    const results = document.getElementById("searchResults");
    if (input && results) {
      const renderSearch = (q) => {
        const query = q.trim().toLowerCase();
        if (!query) {
          results.classList.remove("open");
          results.innerHTML = "";
          return;
        }
        const hits = SEARCH_INDEX.filter(
          (item) => item.title.toLowerCase().includes(query) || item.desc.toLowerCase().includes(query)
        ).slice(0, 8);

        if (hits.length === 0) {
          results.innerHTML = '<div class="search-item"><div class="search-item-desc">Ничего не найдено</div></div>';
        } else {
          results.innerHTML = hits
            .map(
              (h) => `
              <a class="search-item" href="${h.href}">
                <div class="search-item-title">${h.title}</div>
                <div class="search-item-desc">${h.desc}</div>
              </a>`
            )
            .join("");
        }
        results.classList.add("open");
      };

      input.addEventListener("input", (e) => renderSearch(e.target.value));
      input.addEventListener("focus", (e) => renderSearch(e.target.value));
      document.addEventListener("click", (e) => {
        if (!e.target.closest(".search-box")) results.classList.remove("open");
      });
      document.addEventListener("keydown", (e) => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
          e.preventDefault();
          input.focus();
        }
      });
    }
  }

  function initCopyButtons() {
    document.querySelectorAll(".copy-btn").forEach((btn) => {
      btn.addEventListener("click", async () => {
        const block = btn.closest(".code-block");
        const code = block ? block.querySelector("pre code")?.innerText || "" : "";
        try {
          await navigator.clipboard.writeText(code);
          const old = btn.textContent;
          btn.textContent = "Скопировано!";
          setTimeout(() => (btn.textContent = old), 1500);
        } catch {
          btn.textContent = "Ошибка";
        }
      });
    });
  }

  function initTabs() {
    document.querySelectorAll(".tabs").forEach((container) => {
      const buttons = container.querySelectorAll(".tab-btn");
      const panels = container.querySelectorAll(".tab-panel");
      buttons.forEach((btn, idx) => {
        btn.addEventListener("click", () => {
          buttons.forEach((b) => b.classList.remove("active"));
          panels.forEach((p) => p.classList.remove("active"));
          btn.classList.add("active");
          if (panels[idx]) panels[idx].classList.add("active");
        });
      });
    });
  }

  function initQuiz() {
    const scoreBox = document.getElementById("quizScore");
    const questions = document.querySelectorAll(".quiz-q");
    if (!questions.length) return;

    let answered = 0;
    let correct = 0;

    questions.forEach((q) => {
      const opts = q.querySelectorAll(".quiz-opt");
      const explain = q.querySelector(".quiz-explain");
      let locked = false;

      opts.forEach((opt) => {
        opt.addEventListener("click", () => {
          if (locked) return;
          locked = true;
          answered++;
          const isCorrect = opt.dataset.correct === "true";
          if (isCorrect) {
            correct++;
            opt.classList.add("correct");
          } else {
            opt.classList.add("wrong");
            q.querySelector('.quiz-opt[data-correct="true"]')?.classList.add("correct");
          }
          if (explain) explain.classList.add("show");
          if (scoreBox) {
            scoreBox.textContent = `Результат: ${correct} из ${answered} (всего вопросов: ${questions.length})`;
          }
        });
      });
    });
  }

  document.addEventListener("DOMContentLoaded", () => {
    renderSidebar();
    initTopbar();
    initCopyButtons();
    initTabs();
    initQuiz();
  });
})();

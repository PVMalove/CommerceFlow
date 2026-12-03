(function () {
  if (typeof window === "undefined") return;
  if (document.getElementById("ttsPlayerBar")) return;

  const synth = "speechSynthesis" in window ? window.speechSynthesis : null;
  const content = document.querySelector("main .content");
  if (!content) return;

  const STORE_VOICE = "pf_tts_voice_v2";
  const STORE_RATE = "pf_tts_rate_v2";
  const STORE_SCROLL = "pf_tts_autoscroll";

  // Возможные адреса локального нейросетевого сервера озвучки (site/voice-server.py)
  const NEURAL_CANDIDATES =
    location.protocol === "http:" || location.protocol === "https:"
      ? ["", "http://127.0.0.1:8765"]
      : ["http://127.0.0.1:8765"];

  // Обширный словарь естественного русского произношения IT-терминов
  const PRONUNCIATION_RULES = [
    // Убираем пути и расширения файлов вроде backend/.../OrderDbContext.cs → читаем аккуратно
    [/backend\/[A-Za-z0-9_./-]+\/([A-Za-z0-9_-]+)\.(cs|sql|proto|yaml|yml|json|js)\b/gi, "файл $1"],
    [/\b([A-Za-z0-9_-]+)\.(cs|sql|proto|yaml|yml|json|js|html|md)\b/gi, "$1"],

    // Составные термины (сначала длинные!)
    [/\bASP\.NET\s*Core\b/gi, "А Эс Пэ Дот нет Кор"],
    [/\bASP\.NET\b/gi, "А Эс Пэ Дот нет"],
    [/\bEntity\s*Framework\s*Core\b/gi, "Энтити Фреймворк Кор"],
    [/\bEF\s*Core\b/gi, "Е Эф Кор"],
    [/\b\.NET\b/gi, "Дот нет"],
    [/\bC#\b/g, "Си шарп"],
    [/\bChange\s*Tracker\b/gi, "чейндж трекер"],
    [/\bCircuit\s*Breaker\b/gi, "сёркит брейкер"],
    [/\bRate\s*Limit(?:er|ing)?\b/gi, "рейт лимитер"],
    [/\bRetry\s*Budget\b/gi, "ретрай бюджет"],
    [/\bRetry\s*Storm\b/gi, "шторм ретраев"],
    [/\bCache\s*Stampede\b/gi, "кэш стэмпид"],
    [/\bSingle[\s-]*Flight\b/gi, "сингл флайт"],
    [/\bValue\s*Object(?:s)?\b/gi, "вэлью обджект"],
    [/\bClean\s*Architecture\b/gi, "чистая архитектура"],
    [/\bEvent\s*Sourcing\b/gi, "ивент сорсинг"],
    [/\bSystem\s*Design\b/gi, "систем дизайн"],
    [/\bCode\s*Review\b/gi, "код ревью"],
    [/\bGraceful\s*Shutdown\b/gi, "грейсфул шатдаун"],
    [/\bRead[\s-]*Replica(?:s)?\b/gi, "рид реплика"],
    [/\bWrite\s*Skew\b/gi, "райт скью"],
    [/\bLost\s*Update\b/gi, "лост апдейт"],
    [/\bDual[\s-]*Write\b/gi, "двойная запись"],
    [/\bCaptive\s*Dependency\b/gi, "захваченная зависимость"],
    [/\bUnit\s*of\s*Work\b/gi, "юнит оф ворк"],
    [/\bToken\s*Exchange\b/gi, "обмен токенов"],
    [/\bGarbage\s*Collector\b/gi, "сборщик мусора"],
    [/\bThread\s*Pool\b/gi, "тред пул"],
    [/\bConnection\s*Pool\b/gi, "пул соединений"],
    [/\bLoad\s*Balancer\b/gi, "балансировщик нагрузки"],
    [/\bBackground\s*Service\b/gi, "фоновый сервис"],
    [/\bReadOnlySpan\b/gi, "рид онли спэн"],
    [/\bArrayPool\b/gi, "аррей пул"],
    [/\bDbContext\b/gi, "Дэ бэ контекст"],
    [/\bAsNoTracking\b/gi, "ас ноу трекинг"],
    [/\bSplitQuery\b/gi, "сплит квери"],
    [/\bValidateOnBuild\b/gi, "валидейт он билд"],
    [/\bValidateScopes\b/gi, "валидейт скоупс"],
    [/\bCancellationToken\b/gi, "токен отмены"],
    [/\bIAsyncDisposable\b/gi, "асинхронный диспоуз"],
    [/\bIDisposable\b/gi, "ай диспоузабл"],
    [/\bIServiceScopeFactory\b/gi, "фабрика скоупов"],
    [/\bIHttpClientFactory\b/gi, "фабрика эйч ти ти пи клиентов"],
    [/\bHttpClient\b/gi, "эйч ти ти пи клиент"],
    [/\bIOptionsMonitor\b/gi, "ай опшнс монитор"],
    [/\bIOptionsSnapshot\b/gi, "ай опшнс снэпшот"],
    [/\bIOptions\b/gi, "ай опшнс"],
    [/\bSemaphoreSlim\b/gi, "семафор слим"],
    [/\bConcurrentDictionary\b/gi, "конкаррент дикшинари"],
    [/\bValueTask\b/gi, "вэлью таск"],
    [/\bTask\.WhenAll\b/gi, "таск вэн олл"],
    [/\bFOR\s+UPDATE\s+SKIP\s+LOCKED\b/gi, "фор апдейт скип локд"],
    [/\bSKIP\s+LOCKED\b/gi, "скип локд"],
    [/\bFOR\s+UPDATE\b/gi, "фор апдейт"],
    [/\bB-?Tree\b/gi, "би дерево"],

    // Отдельные технологии и термины
    [/\bPostgreSQL\b/gi, "Постгрес"],
    [/\bPostgres\b/gi, "Постгрес"],
    [/\bMS\s*SQL\b/gi, "Эм Эс Эс Кью Эль"],
    [/\bNoSQL\b/gi, "Ноу Эс Кью Эль"],
    [/\bSQL\b/g, "Эс Кью Эль"],
    [/\bMongoDB\b/gi, "Монго Ди Би"],
    [/\bOpenSearch\b/gi, "Оупен Сёрч"],
    [/\bElasticsearch\b/gi, "Эластик сёрч"],
    [/\bRedis\b/gi, "Редис"],
    [/\bKafka\b/gi, "Кафка"],
    [/\bRabbitMQ\b/gi, "Рэббит Эм Кью"],
    [/\bMassTransit\b/gi, "Масс Транзит"],
    [/\bKeycloak\b/gi, "Кейклок"],
    [/\bDapper\b/gi, "Даппер"],
    [/\bNpgsqlDataSource\b/gi, "эн пэ гэ эс кью эль дата сорс"],
    [/\bNpgsql\b/gi, "эн пэ гэ эс кью эль"],
    [/\bTestcontainers\b/gi, "Тестконтейнерс"],
    [/\bOpenTelemetry\b/gi, "Оупен Телеметри"],
    [/\bPrometheus\b/gi, "Прометеус"],
    [/\bGrafana\b/gi, "Графана"],
    [/\bKubernetes\b/gi, "Кубернетес"],
    [/\bK8s\b/gi, "Кубернетес"],
    [/\bDocker\b/gi, "Докер"],
    [/\bNginx\b/gi, "Эн Джин Икс"],
    [/\bIngress\b/gi, "Ингресс"],
    [/\bHelm\b/gi, "Хелм"],
    [/\bLinux\b/gi, "Линукс"],
    [/\bKestrel\b/gi, "Кестрел"],
    [/\bMiddleware\b/gi, "мидлвэр"],
    [/\bSingleton\b/gi, "синглтон"],
    [/\bScoped\b/gi, "скоупт"],
    [/\bTransient\b/gi, "транзиент"],
    [/\bOutbox\b/gi, "аутбокс"],
    [/\bInbox\b/gi, "инбокс"],
    [/\bSaga\b/gi, "сага"],
    [/\bBulkhead\b/gi, "балкхед"],
    [/\bBackpressure\b/gi, "бэкпрешер"],
    [/\bFallback\b/gi, "фоллбэк"],
    [/\bFailover\b/gi, "фейловер"],
    [/\bFail[\s-]*Fast\b/gi, "фэйл фаст"],
    [/\bFail[\s-]*Open\b/gi, "фэйл оупен"],
    [/\bTimeout\b/gi, "таймаут"],
    [/\bDeadlock\b/gi, "дедлок"],
    [/\bThroughput\b/gi, "пропускная способность"],
    [/\bLatency\b/gi, "задержка"],
    [/\bHighload\b/gi, "хайлоад"],
    [/\bBackend\b/gi, "бэкенд"],
    [/\bFrontend\b/gi, "фронтенд"],
    [/\bDevOps\b/gi, "Девопс"],
    [/\bGitOps\b/gi, "ГитОпс"],
    [/\bKeyset\b/gi, "кейсет"],
    [/\bOffset\b/gi, "офсет"],
    [/\bSharding\b/gi, "шардирование"],
    [/\bVacuum\b/gi, "вакуум"],
    [/\bAutovacuum\b/gi, "автовакуум"],
    [/\bFillfactor\b/gi, "филлфактор"],
    [/\bStruct\b/gi, "стракт"],
    [/\bRecord\b/gi, "рекорд"],
    [/\bSealed\b/gi, "силд"],
    [/\bClass\b/gi, "класс"],
    [/\bSpan\b/gi, "спэн"],
    [/\bAsync\b/gi, "асинк"],
    [/\bAwait\b/gi, "эвейт"],
    [/\bBoxing\b/gi, "боксинг"],
    [/\bCheckout\b/gi, "чекаут"],
    [/\bStorefront\b/gi, "сторфронт"],
    [/\bProductsFlow\b/gi, "Продактс Флоу"],
    [/\bCommerceFlow\b/gi, "Коммерс Флоу"],
    [/\bWebhook(?:s)?\b/gi, "вебхук"],
    [/\bCookie(?:s)?\b/gi, "куки"],
    [/\bSnapshot\b/gi, "снэпшот"],
    [/\bCommit\b/gi, "коммит"],
    [/\bRollback\b/gi, "роллбэк"],
    [/\bRetry\b/gi, "ретрай"],
    [/\bBackoff\b/gi, "бэкофф"],
    [/\bJitter\b/gi, "джиттер"],
    [/\bPrimary\b/gi, "праймари"],
    [/\bReplica\b/gi, "реплика"],
    [/\bMVCC\b/g, "Эм Ви Си Си"],
    [/\bACID\b/g, "Эйсид"],
    [/\bCRUD\b/g, "Крад"],
    [/\bCQRS\b/g, "Си Кью Ар Эс"],
    [/\bDDD\b/g, "Ди Ди Ди"],
    [/\bSOLID\b/g, "Солид"],
    [/\bgRPC\b/gi, "Джи Ар Пи Си"],
    [/\bHTTP\/2\b/gi, "Эйч Ти Ти Пи два"],
    [/\bHTTP\/3\b/gi, "Эйч Ти Ти Пи три"],
    [/\bHTTPS\b/g, "Эйч Ти Ти Пи Эс"],
    [/\bHTTP\b/g, "Эйч Ти Ти Пи"],
    [/\bREST\b/g, "Рест"],
    [/\bAPI\b/g, "Эй Пи Ай"],
    [/\bJWT\b/g, "Джей Дабл Ю Ти"],
    [/\bOAuth\s*2(\.0)?\b/gi, "О Аус два"],
    [/\bOAuth\b/gi, "О Аус"],
    [/\bOIDC\b/g, "Оупен Ай Ди Коннект"],
    [/\bPKCE\b/g, "Пи Кей Си И"],
    [/\bCSRF\b/g, "Си Эс Ар Эф"],
    [/\bXSS\b/g, "Икс Эс Эс"],
    [/\bAES[\s-]*256[\s-]*GCM\b/gi, "А Е Эс двести пятьдесят шесть Джи Си Эм"],
    [/\bAesGcm\b/gi, "А Е Эс Джи Си Эм"],
    [/\bHMAC\b/gi, "Эйч Мак"],
    [/\bBFF\b/g, "Би Эф Эф"],
    [/\bDI\b/g, "Ди Ай"],
    [/\bGC\b/g, "сборщик мусора"],
    [/\bLOH\b/g, "куча больших объектов"],
    [/\bPOH\b/g, "куча закреплённых объектов"],
    [/\bDATAS\b/g, "Датас"],
    [/\bCLR\b/g, "Си Эл Ар"],
    [/\bJIT\b/g, "Джит"],
    [/\bCI\/CD\b/gi, "Си Ай Си Ди"],
    [/\bOTel\b/gi, "Оупен Телеметри"],
    [/\bSLO\b/g, "Эс Эл О"],
    [/\bSLA\b/g, "Эс Эл Эй"],
    [/\bRPS\b/g, "запросов в секунду"],
    [/\bDLQ\b/g, "очередь битых сообщений"],
    [/\bTTL\b/g, "время жизни"],
    [/\bLRU\b/g, "Эл Ар Ю"],
    [/\bOOMKilled\b/gi, "аут оф мемори килл"],
    [/\bOOM\b/g, "нехватка памяти"],
    [/\bPII\b/g, "персональные данные"],
    [/\bRFC\b/g, "Ар Эф Си"],
    [/\bADR\b/g, "Эй Ди Ар"],
    [/\bSTAR\b/g, "Стар"],
    [/\bDDL\b/g, "Ди Ди Эль"],
    [/\bDML\b/g, "Ди Эм Эль"],
    [/\bN\+1\b/g, "Эн плюс один"],
    [/\bO\(1\)/g, "О от единицы"],
    [/\bO\(N\)/gi, "О от Эн"],
    [/\bO\(log\s*N\)/gi, "О от логарифм Эн"],
    [/\bp95\b/gi, "пэ девяносто пять"],
    [/\bp99\b/gi, "пэ девяносто девять"],
    [/(\d+)\s*мс\b/gi, "$1 миллисекунд"],
    [/(\d+)\s*КБ\b/g, "$1 килобайт"],
    [/(\d+)\s*МБ\b/g, "$1 мегабайт"],
    [/(\d+)\s*ГБ\b/g, "$1 гигабайт"],
    [/(\d+)\s*ТБ\b/g, "$1 терабайт"],
    [/(\d+)\s*с\b/g, "$1 секунд"],

    // Убираем синтаксический мусор, который ломает интонацию и паузы
    [/<[^>]{1,24}>/g, " "],
    [/\(\s*\)/g, " "],
    [/[→←↗↘▶⏸⏹⏮⏭🔊🔇⚙★]/g, " "],
    [/[|•·]/g, ", "],
    [/\s*—\s*/g, ", "],
    [/\s*\/\s*/g, " или "],
    [/[`*_~]/g, ""],
  ];

  function normalizeForSpeech(raw) {
    let text = String(raw || "")
      .replace(/[\u{1F300}-\u{1FAFF}\u{2600}-\u{27BF}]/gu, " ")
      .replace(/\s+/g, " ")
      .trim();
    if (!text) return "";
    for (const [pattern, replacement] of PRONUNCIATION_RULES) {
      text = text.replace(pattern, replacement);
    }
    text = text
      .replace(/\s+([,.;:!?])/g, "$1")
      .replace(/,\s*,+/g, ",")
      .replace(/\s{2,}/g, " ")
      .trim();
    // Гарантируем конечную пунктуацию для естественной интонации завершения фразы
    if (text && !/[.!?…]$/.test(text)) {
      text += ".";
    }
    return text;
  }

  function rankBrowserVoice(v) {
    const lang = (v.lang || "").toLowerCase();
    const name = (v.name || "").toLowerCase();
    if (!lang.startsWith("ru")) return -1;
    let score = 100;
    if (name.includes("natural") || name.includes("online")) score += 70;
    if (name.includes("svetlana") || name.includes("dmitry") || name.includes("dariya")) score += 50;
    if (name.includes("google")) score += 45;
    if (name.includes("milena") || name.includes("yuri") || name.includes("katya")) score += 35;
    if (name.includes("enhanced") || name.includes("premium")) score += 30;
    if (name.includes("yandex") || name.includes("alice") || name.includes("irina") || name.includes("pavel")) score += 25;
    if (name.includes("espeak") || name.includes("mbrola") || name.includes("+")) score -= 80;
    if (!v.localService) score += 10;
    return score;
  }

  function getBrowserRussianVoices() {
    if (!synth) return [];
    const all = synth.getVoices() || [];
    return all
      .map((v) => ({ v, score: rankBrowserVoice(v) }))
      .filter((x) => x.score >= 0)
      .sort((a, b) => b.score - a.score);
  }

  // Селекторы элементов, которые НЕ нужно озвучивать
  const SKIP_SELECTOR = [
    "pre",
    ".code-block",
    "svg",
    "script",
    "style",
    "button",
    "nav",
    ".toc",
    ".hero-actions",
    ".hero-eyebrow",
    ".chapter-footer",
    ".topic-sources",
    ".story-tabs",
    ".story-refs",
    ".story-code-section",
    ".cr-filter-bar",
    ".filter-bar",
    ".kb-hub-controls",
    ".quiz-options",
    ".quiz-header-row",
    "#youtube-shorts",
    ".yt-shorts-section",
    ".e2e-flow-strip",
    ".pill",
    ".topic-badge",
    "[hidden]",
  ].join(",");

  function isHiddenOrSkipped(el) {
    if (!el || el.nodeType !== 1) return true;
    if (el.closest(SKIP_SELECTOR)) return true;
    let parent = el.parentElement;
    while (parent && parent !== content) {
      if (parent.tagName === "DETAILS" && !parent.open) {
        if (el.tagName !== "SUMMARY") return true;
      }
      if (parent.hidden) return true;
      parent = parent.parentElement;
    }
    const style = window.getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden") return true;
    return false;
  }

  function extractCleanNodeText(el) {
    const clone = el.cloneNode(true);
    clone.querySelectorAll(SKIP_SELECTOR).forEach((n) => n.remove());
    return (clone.textContent || "").replace(/\s+/g, " ").trim();
  }

  function splitIntoSentences(text, maxLen) {
    if (text.length <= maxLen) return [text];
    const sentences = text.match(/[^.!?]+[.!?…]*(?:\s+|$)/g) || [text];
    const chunks = [];
    let buf = "";
    for (const rawSent of sentences) {
      const s = rawSent.trim();
      if (!s) continue;
      if ((buf + " " + s).trim().length <= maxLen) {
        buf = (buf ? buf + " " : "") + s;
      } else {
        if (buf) chunks.push(buf);
        if (s.length <= maxLen) {
          buf = s;
        } else {
          const parts = s.split(/,\s+/);
          buf = "";
          for (const part of parts) {
            if ((buf + ", " + part).length <= maxLen) {
              buf = buf ? buf + ", " + part : part;
            } else {
              if (buf) chunks.push(buf);
              buf = part;
            }
          }
        }
      }
    }
    if (buf) chunks.push(buf);
    return chunks;
  }

  function findStoryRoot() {
    const dyn = document.getElementById("interview-story");
    if (dyn) return dyn;
    const headings = Array.from(content.querySelectorAll("h2"));
    const storyH2 = headings.find((h) => /разв[её]рнутый\s+рассказ/i.test(h.textContent || ""));
    return storyH2 ? { startHeading: storyH2 } : null;
  }

  function collectSegments(mode) {
    const segments = [];
    let rootNodes = [];

    if (mode === "story") {
      const storyRoot = findStoryRoot();
      if (storyRoot && storyRoot.nodeType === 1) {
        const activePanel = storyRoot.querySelector(".story-panel.active") || storyRoot;
        rootNodes = [activePanel];
      } else if (storyRoot && storyRoot.startHeading) {
        let cur = storyRoot.startHeading.nextElementSibling;
        while (cur && cur.tagName !== "H2") {
          rootNodes.push(cur);
          cur = cur.nextElementSibling;
        }
      }
    }
    if (!rootNodes.length) rootNodes = [content];

    const READ_SEL = "h1, h2, h3, h4, p, li, blockquote, dt, dd, tr";
    const visited = new Set();

    function pauseForTag(tag) {
      if (tag === "H1" || tag === "H2") return 700;
      if (tag === "H3" || tag === "H4") return 550;
      if (tag === "LI") return 340;
      return 450;
    }

    function processBlock(el) {
      if (visited.has(el) || isHiddenOrSkipped(el)) return;
      if (el.tagName === "P" && el.closest("li, blockquote, td, dd")) return;
      if (el.tagName === "LI" && el.querySelector("li")) return;

      let rawText = "";
      if (el.tagName === "TR") {
        if (el.closest("thead")) return;
        const table = el.closest("table");
        const headers = table
          ? Array.from(table.querySelectorAll("thead th")).map((th) => th.textContent.trim())
          : [];
        const cells = Array.from(el.querySelectorAll("td")).map((td) => extractCleanNodeText(td));
        if (!cells.some(Boolean)) return;
        rawText = cells
          .map((c, idx) => (c ? (headers[idx] ? `${headers[idx]}: ${c}` : c) : ""))
          .filter(Boolean)
          .join(". ");
      } else {
        rawText = extractCleanNodeText(el);
      }

      if (!rawText || rawText.length < 3 || !/[а-яА-ЯёЁ]{2,}/.test(rawText)) return;
      visited.add(el);

      const spoken = normalizeForSpeech(rawText);
      if (!spoken) return;

      // Для нейросети можно брать более цельные фразы до 340 символов; паузы ставим явно после каждого блока!
      const chunks = splitIntoSentences(spoken, 280);
      const endPause = pauseForTag(el.tagName);
      chunks.forEach((ch, idx) => {
        const isLast = idx === chunks.length - 1;
        segments.push({
          el,
          text: ch,
          pauseMs: isLast ? endPause : 220,
        });
      });
    }

    for (const root of rootNodes) {
      if (root.matches && root.matches(READ_SEL)) processBlock(root);
      root.querySelectorAll(READ_SEL).forEach(processBlock);
    }

    return segments;
  }

  // ===== Состояние плеера =====
  const state = {
    engine: "browser", // "neural" | "browser"
    neuralBase: null,
    neuralVoices: [],
    segments: [],
    index: 0,
    playing: false,
    paused: false,
    mode: "full",
    rate: parseFloat(localStorage.getItem(STORE_RATE) || "1.0") || 1.0,
    voiceKey: localStorage.getItem(STORE_VOICE) || "",
    autoScroll: localStorage.getItem(STORE_SCROLL) !== "0",
    activeEl: null,
    runToken: 0,
    pauseTimer: null,
    audio: new Audio(),
    prefetchMap: new Map(), // key -> Promise<string blobUrl>
  };

  // ===== UI =====
  const topbarActions = document.querySelector(".topbar-actions");
  let topBtn = null;
  if (topbarActions) {
    topBtn = document.createElement("button");
    topBtn.type = "button";
    topBtn.className = "btn tts-topbar-btn";
    topBtn.id = "ttsTopToggle";
    topBtn.title = "Озвучить полезный текст страницы голосом";
    topBtn.innerHTML = `<span aria-hidden="true">&#128266;</span> <span>Озвучить</span>`;
    topbarActions.prepend(topBtn);
  }

  const player = document.createElement("aside");
  player.id = "ttsPlayerBar";
  player.className = "tts-player";
  player.setAttribute("aria-label", "Озвучка темы голосом");
  player.hidden = true;
  player.innerHTML = `
    <div class="tts-notice" data-tts-notice hidden>
      <span><strong>Системный голос на Linux (eSpeak) звучит плохо.</strong> Для живого дикторского голоса (Светлана / Дмитрий Neural) запустите в терминале: <code>python3 site/voice-server.py</code></span>
      <button type="button" class="btn tts-copy-cmd" data-tts-copy-cmd>Копировать команду</button>
    </div>
    <div class="tts-player-top">
      <div class="tts-controls">
        <button type="button" class="btn tts-icon-btn" data-tts-prev title="Предыдущий фрагмент">&#9198;</button>
        <button type="button" class="btn btn-primary tts-play-btn" data-tts-play>&#9654; Слушать</button>
        <button type="button" class="btn tts-icon-btn" data-tts-next title="Следующий фрагмент">&#9197;</button>
        <button type="button" class="btn tts-icon-btn" data-tts-stop title="Остановить">&#9209;</button>
      </div>

      <div class="tts-status-wrap">
        <div class="tts-status-line">
          <span class="tts-status-text" data-tts-status>Готово к озвучке</span>
          <span class="tts-meta tabular" data-tts-meta></span>
        </div>
        <div class="tts-progress-track" data-tts-track title="Нажмите, чтобы перемотать">
          <div class="tts-progress-fill" data-tts-fill></div>
        </div>
      </div>

      <div class="tts-options">
        <select class="tts-select" data-tts-mode aria-label="Режим чтения" title="Что озвучивать">
          <option value="full">Вся тема</option>
          <option value="story">Рассказ 5–10 мин</option>
        </select>
        <select class="tts-select" data-tts-rate aria-label="Скорость речи" title="Скорость озвучки">
          <option value="0.85">0.85&times;</option>
          <option value="0.95">0.95&times;</option>
          <option value="1">1.0&times;</option>
          <option value="1.1">1.1&times;</option>
          <option value="1.2">1.2&times;</option>
          <option value="1.35">1.35&times;</option>
        </select>
        <select class="tts-select tts-voice-select" data-tts-voice aria-label="Выбор голоса" title="Голос озвучки"></select>
        <label class="tts-scroll-toggle" title="Плавно прокручивать страницу за читаемым абзацем">
          <input type="checkbox" data-tts-scroll />
          <span>Автоскролл</span>
        </label>
        <button type="button" class="btn tts-icon-btn" data-tts-close title="Скрыть плеер">&times;</button>
      </div>
    </div>
  `;
  document.body.append(player);

  const noticeEl = player.querySelector("[data-tts-notice]");
  const copyCmdBtn = player.querySelector("[data-tts-copy-cmd]");
  const playBtn = player.querySelector("[data-tts-play]");
  const prevBtn = player.querySelector("[data-tts-prev]");
  const nextBtn = player.querySelector("[data-tts-next]");
  const stopBtn = player.querySelector("[data-tts-stop]");
  const closeBtn = player.querySelector("[data-tts-close]");
  const statusEl = player.querySelector("[data-tts-status]");
  const metaEl = player.querySelector("[data-tts-meta]");
  const fillEl = player.querySelector("[data-tts-fill]");
  const trackEl = player.querySelector("[data-tts-track]");
  const modeSelect = player.querySelector("[data-tts-mode]");
  const rateSelect = player.querySelector("[data-tts-rate]");
  const voiceSelect = player.querySelector("[data-tts-voice]");
  const scrollCb = player.querySelector("[data-tts-scroll]");

  scrollCb.checked = state.autoScroll;
  rateSelect.value = String(state.rate);
  if (!rateSelect.value) {
    state.rate = 1.0;
    rateSelect.value = "1";
  }

  copyCmdBtn.addEventListener("click", async () => {
    try {
      await navigator.clipboard.writeText("python3 site/voice-server.py");
      copyCmdBtn.textContent = "Скопировано";
      setTimeout(() => {
        copyCmdBtn.textContent = "Копировать команду";
      }, 1500);
    } catch {}
  });

  async function detectNeuralServer() {
    for (const base of NEURAL_CANDIDATES) {
      const controller = new AbortController();
      const t = setTimeout(() => controller.abort(), 500);
      try {
        const resp = await fetch(`${base}/api/health`, { signal: controller.signal });
        clearTimeout(t);
        if (resp.ok) {
          const data = await resp.json();
          if (data && data.ok && Array.isArray(data.voices) && data.voices.length) {
            state.engine = "neural";
            state.neuralBase = base;
            state.neuralVoices = data.voices;
            return true;
          }
        }
      } catch {
        clearTimeout(t);
      }
    }
    state.engine = "browser";
    return false;
  }

  function populateVoices() {
    voiceSelect.innerHTML = "";
    if (state.engine === "neural") {
      noticeEl.hidden = true;
      const picked =
        state.neuralVoices.find((v) => v.id === state.voiceKey) || state.neuralVoices[0];
      state.voiceKey = picked.id;
      state.neuralVoices.forEach((v) => {
        const opt = document.createElement("option");
        opt.value = v.id;
        opt.textContent = v.label;
        if (v.id === picked.id) opt.selected = true;
        voiceSelect.append(opt);
      });
      return;
    }

    const ranked = getBrowserRussianVoices();
    const bestScore = ranked.length ? ranked[0].score : -1;
    // Если нет хороших нейросетевых/Google/Apple голосов (например только eSpeak на Linux) — показываем подсказку
    noticeEl.hidden = bestScore >= 120;

    if (!ranked.length) {
      const opt = document.createElement("option");
      opt.value = "";
      opt.textContent = "Нет RU-голоса в системе";
      voiceSelect.append(opt);
      return;
    }

    const picked = ranked.find((x) => x.v.name === state.voiceKey)?.v || ranked[0].v;
    state.voiceKey = picked.name;
    ranked.forEach(({ v }) => {
      const opt = document.createElement("option");
      opt.value = v.name;
      opt.textContent = v.name
        .replace(/^Microsoft\s+/i, "")
        .replace(/\s+-\s+Russian\s*\(Russia\)/i, "")
        .replace(/\s+Online\s*\(Natural\)/i, " ★")
        .trim();
      if (v.name === picked.name) opt.selected = true;
      voiceSelect.append(opt);
    });
  }

  if (synth && "onvoiceschanged" in synth) {
    synth.onvoiceschanged = () => {
      if (state.engine !== "neural") populateVoices();
    };
  }

  // ===== Предзагрузка и синтез Neural MP3 =====
  function fetchNeuralBlob(text, voiceId, rate) {
    const key = `${voiceId}|${rate}|${text}`;
    if (state.prefetchMap.has(key)) return state.prefetchMap.get(key);

    const p = fetch(`${state.neuralBase}/api/tts`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ text, voice: voiceId, rate }),
    })
      .then((resp) => {
        if (!resp.ok) throw new Error(`TTS HTTP ${resp.status}`);
        return resp.blob();
      })
      .then((blob) => URL.createObjectURL(blob));

    state.prefetchMap.set(key, p);
    // Не раздуваем память: храним максимум 12 предзагруженных фрагментов
    if (state.prefetchMap.size > 12) {
      const oldestKey = state.prefetchMap.keys().next().value;
      const oldPromise = state.prefetchMap.get(oldestKey);
      state.prefetchMap.delete(oldestKey);
      oldPromise?.then((url) => URL.revokeObjectURL(url)).catch(() => {});
    }
    return p;
  }

  function clearTimersAndPlayback() {
    if (state.pauseTimer) {
      clearTimeout(state.pauseTimer);
      state.pauseTimer = null;
    }
    state.audio.pause();
    state.audio.onended = null;
    state.audio.onerror = null;
    if (synth) synth.cancel();
  }

  function clearHighlight() {
    if (state.activeEl) {
      state.activeEl.classList.remove("tts-reading-now");
      state.activeEl = null;
    }
  }

  function estimateRemainingMin() {
    if (!state.segments.length) return 0;
    let chars = 0;
    for (let i = state.index; i < state.segments.length; i++) {
      chars += state.segments[i].text.length;
    }
    return Math.max(1, Math.round(chars / (850 * state.rate)));
  }

  function updateUI() {
    const total = state.segments.length;
    const pct = total ? Math.min(100, Math.round(((state.index + (state.playing ? 1 : 0)) / total) * 100)) : 0;
    fillEl.style.width = `${pct}%`;

    const engineTag = state.engine === "neural" ? "Нейросеть ★ · " : "";
    if (state.playing && !state.paused) {
      playBtn.innerHTML = "&#9208; Пауза";
      if (topBtn) topBtn.classList.add("tts-active");
      const preview = state.segments[state.index]?.text || "";
      statusEl.textContent = preview.length > 76 ? preview.slice(0, 76) + "…" : preview;
      metaEl.textContent = `${engineTag}${state.index + 1} / ${total} · ~${estimateRemainingMin()} мин`;
    } else if (state.paused) {
      playBtn.innerHTML = "&#9654; Продолжить";
      statusEl.textContent = "Пауза";
      metaEl.textContent = `${engineTag}${state.index + 1} / ${total}`;
    } else {
      playBtn.innerHTML = "&#9654; Слушать";
      if (topBtn) topBtn.classList.remove("tts-active");
      statusEl.textContent = total
        ? `${engineTag}Готово: ${total} фрагментов (~${estimateRemainingMin()} мин)`
        : "Готово к озвучке";
      metaEl.textContent = total ? `0 / ${total}` : "";
    }
  }

  function scheduleNext(token, pauseMs) {
    if (token !== state.runToken || !state.playing || state.paused) return;
    state.pauseTimer = setTimeout(() => {
      if (token !== state.runToken || !state.playing || state.paused) return;
      state.index += 1;
      speakCurrent();
    }, pauseMs);
  }

  async function speakCurrent() {
    if (state.index >= state.segments.length) {
      stopSpeaking();
      statusEl.textContent = "Озвучка темы завершена";
      return;
    }

    const token = ++state.runToken;
    clearTimersAndPlayback();

    const seg = state.segments[state.index];
    clearHighlight();
    if (seg.el && document.body.contains(seg.el)) {
      state.activeEl = seg.el;
      seg.el.classList.add("tts-reading-now");
      if (state.autoScroll) {
        seg.el.scrollIntoView({ behavior: "smooth", block: "center" });
      }
    }

    state.playing = true;
    state.paused = false;
    updateUI();

    if (state.engine === "neural") {
      try {
        // Предзагружаем следующий фрагмент заранее, пока играет текущий!
        const nextSeg = state.segments[state.index + 1];
        if (nextSeg) {
          fetchNeuralBlob(nextSeg.text, state.voiceKey, state.rate).catch(() => {});
        }

        const blobUrl = await fetchNeuralBlob(seg.text, state.voiceKey, state.rate);
        if (token !== state.runToken || !state.playing || state.paused) return;

        state.audio.src = blobUrl;
        state.audio.onended = () => scheduleNext(token, seg.pauseMs);
        state.audio.onerror = () => scheduleNext(token, 200);
        await state.audio.play();
      } catch {
        if (token !== state.runToken) return;
        statusEl.textContent = "Локальный сервер озвучки недоступен — переключение на браузер";
        state.engine = "browser";
        populateVoices();
        speakViaBrowser(seg, token);
      }
      return;
    }

    speakViaBrowser(seg, token);
  }

  function speakViaBrowser(seg, token) {
    if (!synth) {
      statusEl.textContent = "В этом браузере нет SpeechSynthesis. Запустите python3 site/voice-server.py";
      return;
    }
    const utter = new SpeechSynthesisUtterance(seg.text);
    const ranked = getBrowserRussianVoices();
    const voice = ranked.find((x) => x.v.name === state.voiceKey)?.v || ranked[0]?.v || null;
    if (voice) {
      utter.voice = voice;
      utter.lang = voice.lang || "ru-RU";
    } else {
      utter.lang = "ru-RU";
    }
    utter.rate = state.rate;
    utter.pitch = 1.0;

    utter.onend = () => scheduleNext(token, seg.pauseMs);
    utter.onerror = (ev) => {
      if (token !== state.runToken) return;
      if (ev.error === "canceled" || ev.error === "interrupted") return;
      scheduleNext(token, 250);
    };
    synth.speak(utter);
  }

  function startFrom(idx) {
    state.segments = collectSegments(state.mode);
    if (!state.segments.length) {
      statusEl.textContent = "Нет текста для озвучки в этом режиме";
      return;
    }
    state.index = Math.max(0, Math.min(idx, state.segments.length - 1));
    speakCurrent();
  }

  function stopSpeaking() {
    state.runToken += 1;
    clearTimersAndPlayback();
    state.playing = false;
    state.paused = false;
    state.index = 0;
    clearHighlight();
    updateUI();
  }

  async function openPlayer(autoStart) {
    player.hidden = false;
    statusEl.textContent = "Подключаю голос…";
    await detectNeuralServer();
    populateVoices();

    const storyOpt = modeSelect.querySelector('option[value="story"]');
    if (storyOpt) {
      const hasStory = Boolean(findStoryRoot());
      storyOpt.disabled = !hasStory;
      if (!hasStory && state.mode === "story") {
        state.mode = "full";
        modeSelect.value = "full";
      }
    }

    state.segments = collectSegments(state.mode);
    updateUI();

    if (autoStart && !state.playing) {
      // Если нейросеть подключена или есть качественный голос — стартуем сразу;
      // если в системе только ужасный eSpeak — даём увидеть подсказку, но по нажатию «Слушать» всё равно сыграет!
      const ranked = getBrowserRussianVoices();
      const hasGoodVoice = state.engine === "neural" || (ranked.length && ranked[0].score >= 120);
      if (hasGoodVoice) {
        startFrom(state.index);
      }
    }
  }

  function togglePause() {
    if (state.playing && !state.paused) {
      state.paused = true;
      if (state.pauseTimer) {
        clearTimeout(state.pauseTimer);
        state.pauseTimer = null;
      }
      if (state.engine === "neural") {
        state.audio.pause();
      } else if (synth) {
        synth.pause();
      }
      updateUI();
    } else if (state.paused) {
      state.paused = false;
      if (state.engine === "neural") {
        if (state.audio.src && !state.audio.ended) {
          state.audio.play().catch(() => speakCurrent());
          updateUI();
        } else {
          speakCurrent();
        }
      } else if (synth && synth.paused) {
        synth.resume();
        updateUI();
      } else {
        speakCurrent();
      }
    } else {
      startFrom(state.index);
    }
  }

  if (topBtn) {
    topBtn.addEventListener("click", () => {
      if (player.hidden) openPlayer(true);
      else togglePause();
    });
  }

  const hero = content.querySelector(".hero");
  if (hero) {
    const heroBtn = document.createElement("button");
    heroBtn.type = "button";
    heroBtn.className = "btn";
    heroBtn.innerHTML = `<span aria-hidden="true">&#128266;</span> Озвучить тему`;
    heroBtn.addEventListener("click", () => openPlayer(true));
    const actions = hero.querySelector(".hero-actions");
    if (actions) actions.append(heroBtn);
  }

  playBtn.addEventListener("click", togglePause);

  prevBtn.addEventListener("click", () => {
    if (!state.segments.length) state.segments = collectSegments(state.mode);
    if (!state.segments.length) return;
    state.index = Math.max(0, state.index - 1);
    if (state.playing) speakCurrent();
    else updateUI();
  });

  nextBtn.addEventListener("click", () => {
    if (!state.segments.length) state.segments = collectSegments(state.mode);
    if (!state.segments.length) return;
    state.index = Math.min(state.segments.length - 1, state.index + 1);
    if (state.playing) speakCurrent();
    else updateUI();
  });

  stopBtn.addEventListener("click", stopSpeaking);

  closeBtn.addEventListener("click", () => {
    stopSpeaking();
    player.hidden = true;
  });

  trackEl.addEventListener("click", (e) => {
    if (!state.segments.length) state.segments = collectSegments(state.mode);
    if (!state.segments.length) return;
    const rect = trackEl.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
    state.index = Math.min(Math.floor(ratio * state.segments.length), state.segments.length - 1);
    if (state.playing) speakCurrent();
    else updateUI();
  });

  modeSelect.addEventListener("change", () => {
    state.mode = modeSelect.value;
    const wasPlaying = state.playing && !state.paused;
    stopSpeaking();
    state.segments = collectSegments(state.mode);
    updateUI();
    if (wasPlaying) startFrom(0);
  });

  rateSelect.addEventListener("change", () => {
    state.rate = parseFloat(rateSelect.value) || 1.0;
    localStorage.setItem(STORE_RATE, String(state.rate));
    if (state.playing && !state.paused) speakCurrent();
    else updateUI();
  });

  voiceSelect.addEventListener("change", () => {
    state.voiceKey = voiceSelect.value;
    localStorage.setItem(STORE_VOICE, state.voiceKey);
    if (state.playing && !state.paused) speakCurrent();
  });

  scrollCb.addEventListener("change", () => {
    state.autoScroll = scrollCb.checked;
    localStorage.setItem(STORE_SCROLL, state.autoScroll ? "1" : "0");
  });

  window.addEventListener("beforeunload", clearTimersAndPlayback);
  window.addEventListener("pagehide", clearTimersAndPlayback);
})();

(function () {
  if (typeof window === "undefined" || !("speechSynthesis" in window)) return;
  if (document.getElementById("ttsPlayerBar")) return;

  const synth = window.speechSynthesis;
  const content = document.querySelector("main .content");
  if (!content) return;

  const STORE_VOICE = "pf_tts_voice";
  const STORE_RATE = "pf_tts_rate";
  const STORE_SCROLL = "pf_tts_autoscroll";

  // Словарь естественного русского произношения частых IT-терминов
  const PRONUNCIATION_RULES = [
    [/\bASP\.NET\s*Core\b/gi, "А Эс Пэ Дот нет Кор"],
    [/\bASP\.NET\b/gi, "А Эс Пэ Дот нет"],
    [/\b\.NET\b/gi, "Дот нет"],
    [/\bC#\b/g, "Си шарп"],
    [/\bEF\s*Core\b/gi, "Е Эф Кор"],
    [/\bDbContext\b/g, "Дэ бэ контекст"],
    [/\bPostgreSQL\b/gi, "Постгрес Кью Эль"],
    [/\bMS\s*SQL\b/gi, "Эм Эс Эс Кью Эль"],
    [/\bSQL\b/g, "Эс Кью Эль"],
    [/\bNoSQL\b/gi, "Ноу Эс Кью Эль"],
    [/\bMVCC\b/g, "Эм Ви Си Си"],
    [/\bACID\b/g, "Эйсид"],
    [/\bCRUD\b/g, "Крад"],
    [/\bCQRS\b/g, "Си Кью Ар Эс"],
    [/\bDDD\b/g, "Ди Ди Ди"],
    [/\bSOLID\b/g, "Солид"],
    [/\bgRPC\b/gi, "Джи Ар Пи Си"],
    [/\bHTTP\/2\b/gi, "Эйч Ти Ти Пи два"],
    [/\bHTTP\/3\b/gi, "Эйч Ти Ти Пи три"],
    [/\bHTTP\b/g, "Эйч Ти Ти Пи"],
    [/\bHTTPS\b/g, "Эйч Ти Ти Пи Эс"],
    [/\bREST\b/g, "Рест"],
    [/\bAPI\b/g, "Эй Пи Ай"],
    [/\bJWT\b/g, "Джей Дабл Ю Ти"],
    [/\bOAuth\s*2(\.0)?\b/gi, "О Аус два"],
    [/\bOAuth\b/gi, "О Аус"],
    [/\bOIDC\b/g, "Оупен Ай Ди Коннект"],
    [/\bPKCE\b/g, "Пи Кей Си И"],
    [/\bCSRF\b/g, "Си Эс Ар Эф"],
    [/\bXSS\b/g, "Икс Эс Эс"],
    [/\bBFF\b/g, "Би Эф Эф"],
    [/\bDI\b/g, "Ди Ай"],
    [/\bGC\b/g, "сборщик мусора"],
    [/\bLOH\b/g, "Лардж Обджект Хип"],
    [/\bPOH\b/g, "Пиннед Обджект Хип"],
    [/\bDATAS\b/g, "Датас"],
    [/\bCLR\b/g, "Си Эл Ар"],
    [/\bJIT\b/g, "Джит"],
    [/\bK8s\b/gi, "Кубернетес"],
    [/\bCI\/CD\b/gi, "Си Ай Си Ди"],
    [/\bOTel\b/gi, "Оупен Телеметри"],
    [/\bSLO\b/g, "Эс Эл О"],
    [/\bSLA\b/g, "Эс Эл Эй"],
    [/\bRPS\b/g, "запросов в секунду"],
    [/\bDLQ\b/g, "Ди Эл Кью"],
    [/\bTTL\b/g, "Ти Ти Эл"],
    [/\bLRU\b/g, "Эл Ар Ю"],
    [/\bOOMKilled\b/gi, "аут оф мемори килл"],
    [/\bOOM\b/g, "аут оф мемори"],
    [/\bPII\b/g, "персональные данные"],
    [/\bRFC\b/g, "Ар Эф Си"],
    [/\bADR\b/g, "Эй Ди Ар"],
    [/\bSTAR\b/g, "Стар"],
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
    [/[→←↗↘▶⏸⏹⏮⏭🔊🔇⚙]/g, " "],
    [/[|•·]/g, ", "],
    [/\s*—\s*/g, ", "],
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
    text = text.replace(/\s+([,.;:!?])/g, "$1").replace(/\s{2,}/g, " ").trim();
    return text;
  }

  // Приоритет самых приятных русскоязычных нейросетевых голосов
  function rankVoice(v) {
    const lang = (v.lang || "").toLowerCase();
    const name = (v.name || "").toLowerCase();
    let score = 0;

    if (lang.startsWith("ru")) score += 100;
    else return -1;

    // Самые естественные голоса (Edge Natural / Chrome Google / macOS Enhanced)
    if (name.includes("natural") || name.includes("online")) score += 60;
    if (name.includes("svetlana") || name.includes("dmitry") || name.includes("dariya")) score += 45;
    if (name.includes("google")) score += 40;
    if (name.includes("milena") || name.includes("yuri") || name.includes("katya")) score += 35;
    if (name.includes("enhanced") || name.includes("premium")) score += 30;
    if (name.includes("yandex") || name.includes("alice") || name.includes("irina") || name.includes("pavel")) score += 20;
    if (name.includes("espeak") || name.includes("mbrola")) score -= 40;
    if (!v.localService) score += 10;

    return score;
  }

  function getRussianVoices() {
    const all = synth.getVoices() || [];
    const ru = all
      .map((v) => ({ v, score: rankVoice(v) }))
      .filter((x) => x.score >= 0)
      .sort((a, b) => b.score - a.score)
      .map((x) => x.v);
    if (ru.length) return ru;
    return all;
  }

  // Селекторы элементов, которые НЕ нужно озвучивать (код, кнопки, видео, меню)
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
    // Пропускаем содержимое закрытых <details>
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

  function splitIntoChunks(text, maxLen) {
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
          // Режем сверхдлинное предложение по запятым/пробелам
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
    // 1. Динамический блок рассказа 5-10 мин на обычных главах
    const dyn = document.getElementById("interview-story");
    if (dyn) return dyn;
    // 2. Раздел «Развёрнутый рассказ для интервью» в конспектах Базы знаний
    const headings = Array.from(content.querySelectorAll("h2"));
    const storyH2 = headings.find((h) => /разв[её]рнутый\s+рассказ/i.test(h.textContent || ""));
    if (storyH2) {
      return { startHeading: storyH2 };
    }
    return null;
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
        // Собираем элементы между h2 «Развёрнутый рассказ» и следующим h2
        let cur = storyRoot.startHeading.nextElementSibling;
        while (cur && cur.tagName !== "H2") {
          rootNodes.push(cur);
          cur = cur.nextElementSibling;
        }
      }
    }

    if (!rootNodes.length) {
      rootNodes = [content];
    }

    const READ_SEL = "h1, h2, h3, h4, p, li, blockquote, dt, dd, tr";
    const visited = new Set();

    function processBlock(el) {
      if (visited.has(el) || isHiddenOrSkipped(el)) return;

      // Если элемент внутри уже добавленного родителя (например <p> внутри <li> или <blockquote>) — избегаем дублей
      if (el.tagName === "P" && el.closest("li, blockquote, td, dd")) return;
      if (el.tagName === "LI" && el.querySelector("li")) return;

      let rawText = "";
      if (el.tagName === "TR") {
        // Пропускаем заголовок таблицы (thead), читаем строки tbody парами «колонка: значение»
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

      if (!rawText || rawText.length < 3) return;
      // Пропускаем чисто технические строки из одних цифр/кода
      if (!/[а-яА-ЯёЁa-zA-Z]{2,}/.test(rawText)) return;

      visited.add(el);
      const spoken = normalizeForSpeech(rawText);
      if (!spoken) return;

      const chunks = splitIntoChunks(spoken, 230);
      for (const ch of chunks) {
        segments.push({ el, text: ch });
      }
    }

    for (const root of rootNodes) {
      if (root.matches && root.matches(READ_SEL)) processBlock(root);
      root.querySelectorAll(READ_SEL).forEach(processBlock);
    }

    return segments;
  }

  // ===== Состояние плеера =====
  const state = {
    segments: [],
    index: 0,
    playing: false,
    paused: false,
    mode: "full", // "full" | "story"
    rate: parseFloat(localStorage.getItem(STORE_RATE) || "1.05") || 1.05,
    voiceName: localStorage.getItem(STORE_VOICE) || "",
    autoScroll: localStorage.getItem(STORE_SCROLL) !== "0",
    activeEl: null,
    utteranceToken: 0,
  };

  // ===== UI: кнопка в шапке + плавающий плеер внизу =====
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
          <option value="0.9">0.9&times;</option>
          <option value="1">1.0&times;</option>
          <option value="1.05">1.05&times;</option>
          <option value="1.15">1.15&times;</option>
          <option value="1.25">1.25&times;</option>
          <option value="1.4">1.4&times;</option>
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
    state.rate = 1.05;
    rateSelect.value = "1.05";
  }

  function populateVoices() {
    const voices = getRussianVoices();
    voiceSelect.innerHTML = "";
    if (!voices.length) {
      const opt = document.createElement("option");
      opt.value = "";
      opt.textContent = "Системный голос";
      voiceSelect.append(opt);
      return;
    }

    let picked = voices.find((v) => v.name === state.voiceName) || voices[0];
    state.voiceName = picked.name;

    voices.forEach((v) => {
      const opt = document.createElement("option");
      opt.value = v.name;
      const cleanName = v.name
        .replace(/^Microsoft\s+/i, "")
        .replace(/\s+-\s+Russian\s*\(Russia\)/i, "")
        .replace(/\s+Online\s*\(Natural\)/i, " ★")
        .trim();
      opt.textContent = cleanName || v.name;
      if (v.name === picked.name) opt.selected = true;
      voiceSelect.append(opt);
    });
  }

  populateVoices();
  if ("onvoiceschanged" in synth) {
    synth.onvoiceschanged = populateVoices;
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
    // ~920 символов в минуту на скорости 1.0x
    return Math.max(1, Math.round(chars / (920 * state.rate)));
  }

  function updateUI() {
    const total = state.segments.length;
    const pct = total ? Math.min(100, Math.round(((state.index + (state.playing ? 1 : 0)) / total) * 100)) : 0;
    fillEl.style.width = `${pct}%`;

    if (state.playing && !state.paused) {
      playBtn.innerHTML = "&#9208; Пауза";
      if (topBtn) topBtn.classList.add("tts-active");
      const preview = state.segments[state.index]?.text || "";
      statusEl.textContent = preview.length > 78 ? preview.slice(0, 78) + "…" : preview;
      metaEl.textContent = `${state.index + 1} / ${total} · ~${estimateRemainingMin()} мин`;
    } else if (state.paused) {
      playBtn.innerHTML = "&#9654; Продолжить";
      statusEl.textContent = "Пауза";
      metaEl.textContent = `${state.index + 1} / ${total}`;
    } else {
      playBtn.innerHTML = "&#9654; Слушать";
      if (topBtn) topBtn.classList.remove("tts-active");
      statusEl.textContent = total ? `Готово: ${total} фрагментов (~${estimateRemainingMin()} мин)` : "Готово к озвучке";
      metaEl.textContent = total ? `0 / ${total}` : "";
    }
  }

  function getSelectedVoice() {
    const voices = getRussianVoices();
    return voices.find((v) => v.name === state.voiceName) || voices[0] || null;
  }

  function speakCurrent() {
    if (state.index >= state.segments.length) {
      stopSpeaking();
      statusEl.textContent = "Озвучка темы завершена";
      return;
    }

    const token = ++state.utteranceToken;
    synth.cancel();

    const seg = state.segments[state.index];
    clearHighlight();
    if (seg.el && document.body.contains(seg.el)) {
      state.activeEl = seg.el;
      seg.el.classList.add("tts-reading-now");
      if (state.autoScroll) {
        seg.el.scrollIntoView({ behavior: "smooth", block: "center" });
      }
    }

    const utter = new SpeechSynthesisUtterance(seg.text);
    const voice = getSelectedVoice();
    if (voice) {
      utter.voice = voice;
      utter.lang = voice.lang || "ru-RU";
    } else {
      utter.lang = "ru-RU";
    }
    utter.rate = state.rate;
    utter.pitch = 1.0;

    utter.onend = () => {
      if (token !== state.utteranceToken || !state.playing || state.paused) return;
      state.index += 1;
      speakCurrent();
    };

    utter.onerror = (ev) => {
      if (token !== state.utteranceToken) return;
      if (ev.error === "canceled" || ev.error === "interrupted") return;
      state.index += 1;
      if (state.playing && !state.paused) speakCurrent();
    };

    state.playing = true;
    state.paused = false;
    updateUI();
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
    state.utteranceToken += 1;
    synth.cancel();
    state.playing = false;
    state.paused = false;
    state.index = 0;
    clearHighlight();
    updateUI();
  }

  function openPlayer(autoStart) {
    player.hidden = false;
    // Проверяем, доступен ли режим «Рассказ 5-10 мин» (мог подгрузиться асинхронно)
    const storyOpt = modeSelect.querySelector('option[value="story"]');
    if (storyOpt) {
      const hasStory = Boolean(findStoryRoot());
      storyOpt.disabled = !hasStory;
      if (!hasStory && state.mode === "story") {
        state.mode = "full";
        modeSelect.value = "full";
      }
    }
    if (!state.segments.length) {
      state.segments = collectSegments(state.mode);
      updateUI();
    }
    if (autoStart && !state.playing) {
      startFrom(state.index);
    }
  }

  // ===== Обработчики =====
  if (topBtn) {
    topBtn.addEventListener("click", () => {
      if (player.hidden) {
        openPlayer(true);
      } else if (state.playing && !state.paused) {
        synth.pause();
        state.paused = true;
        updateUI();
      } else if (state.paused) {
        synth.resume();
        state.paused = false;
        updateUI();
      } else {
        openPlayer(true);
      }
    });
  }

  // Также добавим удобную кнопку в Hero, если он есть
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

  playBtn.addEventListener("click", () => {
    if (state.playing && !state.paused) {
      // На Linux/некоторых браузерах pause/resume бывает капризным — сохраняем индекс и делаем паузу
      state.paused = true;
      synth.pause();
      updateUI();
    } else if (state.paused) {
      state.paused = false;
      if (synth.paused) {
        synth.resume();
        updateUI();
      } else {
        speakCurrent();
      }
    } else {
      startFrom(state.index);
    }
  });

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
    const targetIdx = Math.floor(ratio * state.segments.length);
    state.index = Math.min(targetIdx, state.segments.length - 1);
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
    state.rate = parseFloat(rateSelect.value) || 1.05;
    localStorage.setItem(STORE_RATE, String(state.rate));
    if (state.playing && !state.paused) speakCurrent();
    else updateUI();
  });

  voiceSelect.addEventListener("change", () => {
    state.voiceName = voiceSelect.value;
    localStorage.setItem(STORE_VOICE, state.voiceName);
    if (state.playing && !state.paused) speakCurrent();
  });

  scrollCb.addEventListener("change", () => {
    state.autoScroll = scrollCb.checked;
    localStorage.setItem(STORE_SCROLL, state.autoScroll ? "1" : "0");
  });

  window.addEventListener("beforeunload", () => synth.cancel());
  window.addEventListener("pagehide", () => synth.cancel());
})();

(function () {
  const NODES = window.PF_LEARN_HARNESS_DATA || [];
  if (!NODES.length) return;

  const NODE_BY_NUM = Object.fromEntries(NODES.map((n) => [n.num, n]));
  const STORE_KEY = "pf_learn_harness_v1";
  const AI_KEY = "pf_learn_harness_ai_v1";

  const STAGE_ROWS = [
    ["K1", "K2", "K3", "K4", "K5", "K6"],
    ["K7", "K8", "K9", "K10", "K11", "K12", "K13"],
    ["K14", "K15", "K16", "K17", "K18", "K19", "K20"],
    ["K21", "K22", "K23", "K24", "K25", "K26", "K27", "K28", "K29"],
    ["K30", "K31", "K32", "K33", "K34", "K35"],
  ];

  function loadGraph() {
    try {
      const raw = JSON.parse(localStorage.getItem(STORE_KEY) || "{}");
      return raw && typeof raw === "object" ? raw : {};
    } catch {
      return {};
    }
  }

  function saveGraph(g) {
    localStorage.setItem(STORE_KEY, JSON.stringify(g));
  }

  function loadAiCfg() {
    try {
      return JSON.parse(localStorage.getItem(AI_KEY) || "{}") || {};
    } catch {
      return {};
    }
  }

  function saveAiCfg(cfg) {
    localStorage.setItem(AI_KEY, JSON.stringify(cfg));
  }

  function getNodeState(graph, num) {
    return (
      graph[num] || {
        status: "unmeasured", // unmeasured | gap | learning | mastered
        stepDone: [],
        probeScores: {},
        notes: [],
        reviews: 0,
        nextReviewAt: 0,
        updatedAt: 0,
      }
    );
  }

  function isDueForReview(st) {
    return st.status === "mastered" && st.nextReviewAt > 0 && Date.now() >= st.nextReviewAt;
  }

  function esc(str) {
    return String(str || "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  // ===== DAG Helpers =====
  function getAncestorSubgraph(targetNum) {
    const visited = new Set();
    const order = [];
    function dfs(num) {
      if (visited.has(num) || !NODE_BY_NUM[num]) return;
      visited.add(num);
      for (const dep of NODE_BY_NUM[num].deps) dfs(dep);
      order.push(num);
    }
    dfs(targetNum);
    return order; // topological order: prerequisites first, target last
  }

  // Zero-token keyword coverage analyzer for Think-Out-Loud answers
  function analyzeKeywords(userText, keywords) {
    const low = (userText || "").toLowerCase();
    const matched = [];
    const missed = [];
    (keywords || []).forEach((kw) => {
      const stem = kw.toLowerCase().replace(/[()`]/g, "");
      // Match either full token or Russian stem (first 5-6 chars for Cyrillic words)
      const probe = /^[а-яё]{6,}$/.test(stem) ? stem.slice(0, Math.max(5, stem.length - 2)) : stem;
      if (probe && low.includes(probe)) matched.push(kw);
      else missed.push(kw);
    });
    return { matched, missed };
  }

  function recomputeNodeStatus(graph, num) {
    const node = NODE_BY_NUM[num];
    const st = getNodeState(graph, num);
    const pVals = Object.values(st.probeScores || {});
    const gaps = pVals.filter((v) => v === "gap").length;
    const solids = pVals.filter((v) => v === "solid").length;
    const stepsRatio = node.steps.length ? (st.stepDone || []).length / node.steps.length : 0;

    if (gaps > 0) {
      st.status = "gap";
    } else if (solids >= Math.min(3, node.probes.length) || (solids >= 2 && stepsRatio >= 0.75)) {
      st.status = "mastered";
      const days = [1, 3, 7, 14, 30][Math.min(st.reviews || 0, 4)];
      if (!st.nextReviewAt) st.nextReviewAt = Date.now() + days * 86400_000;
    } else if (pVals.length > 0 || (st.stepDone || []).length > 0) {
      st.status = "learning";
    } else {
      st.status = "unmeasured";
    }
    st.updatedAt = Date.now();
    graph[num] = st;
    saveGraph(graph);
  }

  // Optional BYOK / Local Ollama AI Mentor critique (only called when explicitly clicked by user)
  async function askAiMentor(question, userAnswer, referenceAnswer, topicTitle) {
    const cfg = loadAiCfg();
    const base = (cfg.baseUrl || "").trim().replace(/\/+$/, "");
    const model = (cfg.model || "").trim();
    if (!base || !model) {
      throw new Error("Сначала укажите URL и модель в разделе «Мой граф и AI-настройки» (например локальную Ollama http://localhost:11434/v1).");
    }
    const headers = { "Content-Type": "application/json" };
    if (cfg.apiKey) headers["Authorization"] = `Bearer ${cfg.apiKey.trim()}`;

    const resp = await fetch(`${base}/chat/completions`, {
      method: "POST",
      headers,
      body: JSON.stringify({
        model,
        temperature: 0.2,
        messages: [
          {
            role: "system",
            content:
              "Ты строгий, но доброжелательный Staff .NET интервьюер в стиле LearnHarness. Сравни ответ кандидата с эталоном, отметь: 1) что кандидат понял верно, 2) какие конкретные пробелы/ошибки есть, 3) один уточняющий вопрос на углубление. Отвечай на русском кратко (5-8 предложений).",
          },
          {
            role: "user",
            content: `Тема: ${topicTitle}\nВопрос: ${question}\nЭталонный вектор: ${referenceAnswer}\n\nОтвет кандидата:\n${userAnswer || "(пустой ответ)"}`,
          },
        ],
      }),
    });
    if (!resp.ok) throw new Error(`AI endpoint вернул HTTP ${resp.status}`);
    const data = await resp.json();
    return data?.choices?.[0]?.message?.content || "Пустой ответ от модели.";
  }

  // ===== App State =====
  const urlTopic = new URLSearchParams(location.search).get("topic");
  const initialGoal = urlTopic && NODE_BY_NUM[urlTopic.toUpperCase()] ? urlTopic.toUpperCase() : "K25";

  const app = {
    graph: loadGraph(),
    goalNum: initialGoal,
    activeTab: "measure", // measure | plan | teach | practice | knowledge
    // Measure session
    measureQueue: [],
    measureIdx: 0,
    measureRevealed: false,
    // Teach session
    teachTopicNum: initialGoal,
    teachStepIdx: 0,
    teachRevealed: false,
    // Practice session
    practiceQueue: [],
    practiceIdx: 0,
    practiceRevealed: false,
  };

  // DOM mounts
  const goalSelect = document.getElementById("lhGoalSelect");
  const statsBar = document.getElementById("lhStats");
  const dagWrap = document.getElementById("lhDagWrap");
  const workspace = document.getElementById("lhWorkspace");
  const tabBtns = Array.from(document.querySelectorAll("[data-lh-tab]"));

  if (!goalSelect || !dagWrap || !workspace) return;

  // Populate Goal dropdown
  NODES.forEach((n) => {
    const opt = document.createElement("option");
    opt.value = n.num;
    opt.textContent = `${n.num}. ${n.title} (${n.levelLabel})`;
    if (n.num === app.goalNum) opt.selected = true;
    goalSelect.append(opt);
  });

  function renderStats() {
    let mastered = 0, learning = 0, gaps = 0, due = 0, notesCount = 0;
    NODES.forEach((n) => {
      const st = getNodeState(app.graph, n.num);
      if (st.status === "mastered") mastered++;
      else if (st.status === "gap") gaps++;
      else if (st.status === "learning") learning++;
      if (isDueForReview(st)) due++;
      notesCount += (st.notes || []).length;
    });
    statsBar.innerHTML = `
      <div class="stat-card"><div class="stat-value">${mastered} / ${NODES.length}</div><div class="stat-label">Освоено узлов (Mastered)</div></div>
      <div class="stat-card"><div class="stat-value" style="color:var(--amber, #f59e0b);">${gaps}</div><div class="stat-label">Узлов с пробелами</div></div>
      <div class="stat-card"><div class="stat-value" style="color:var(--accent);">${learning}</div><div class="stat-label">В процессе изучения</div></div>
      <div class="stat-card"><div class="stat-value">${due} / ${notesCount}</div><div class="stat-label">К повторению / Заметок</div></div>
    `;
  }

  // ===== Render Interactive SVG DAG =====
  function renderDag() {
    const ancestorSet = new Set(getAncestorSubgraph(app.goalNum));
    const W = 1120;
    const ROW_H = 104;
    const TOP_PAD = 42;
    const H = TOP_PAD + STAGE_ROWS.length * ROW_H + 24;
    const BOX_W = 106;
    const BOX_H = 44;

    const coords = {};
    STAGE_ROWS.forEach((row, rIdx) => {
      const count = row.length;
      const gap = (W - 60 - count * BOX_W) / Math.max(1, count - 1);
      const startX = count === 1 ? (W - BOX_W) / 2 : 30;
      row.forEach((num, cIdx) => {
        const x = startX + cIdx * (BOX_W + gap);
        const y = TOP_PAD + rIdx * ROW_H;
        coords[num] = { x, y, cx: x + BOX_W / 2, cy: y + BOX_H / 2 };
      });
    });

    const stageLabels = [
      "Этап 1 · База C# & Web",
      "Этап 2 · Middle (SQL, EF, DI, Потоки)",
      "Этап 3 · Senior Runtime, Сеть & Security",
      "Этап 4 · БД, Distributed, Saga & Ops",
      "Этап 5 · System Design & Staff",
    ];

    let edgesSvg = "";
    NODES.forEach((n) => {
      const to = coords[n.num];
      n.deps.forEach((depNum) => {
        const from = coords[depNum];
        if (!from || !to) return;
        const onPath = ancestorSet.has(n.num) && ancestorSet.has(depNum);
        const x1 = from.cx;
        const y1 = from.y + BOX_H;
        const x2 = to.cx;
        const y2 = to.y;
        const my = (y1 + y2) / 2;
        const cls = onPath ? "lh-edge lh-edge-active" : "lh-edge";
        edgesSvg += `<path class="${cls}" d="M ${x1} ${y1} C ${x1} ${my}, ${x2} ${my}, ${x2} ${y2}" marker-end="url(#${onPath ? "lh-arr-active" : "lh-arr"})" />`;
      });
    });

    let labelsSvg = "";
    stageLabels.forEach((lbl, rIdx) => {
      labelsSvg += `<text x="30" y="${TOP_PAD + rIdx * ROW_H - 12}" class="lh-stage-label">${esc(lbl)}</text>`;
    });

    let nodesSvg = "";
    NODES.forEach((n) => {
      const c = coords[n.num];
      const st = getNodeState(app.graph, n.num);
      const due = isDueForReview(st);
      const onPath = ancestorSet.has(n.num);
      const isGoal = n.num === app.goalNum;
      const shortTitle = n.title.length > 15 ? n.title.slice(0, 14) + "…" : n.title;
      const stateCls = `lh-node-${st.status}`;
      const pathCls = onPath ? "lh-node-onpath" : "lh-node-dim";
      const goalCls = isGoal ? "lh-node-goal" : "";
      const dueDot = due ? `<circle cx="${c.x + BOX_W - 8}" cy="${c.y + 8}" r="4.5" class="lh-due-dot" />` : "";

      nodesSvg += `
        <g class="lh-node ${stateCls} ${pathCls} ${goalCls}" data-lh-node="${n.num}" tabindex="0" role="button" aria-label="${esc(n.num + ' ' + n.title)}">
          <title>${esc(n.num + ": " + n.fullTitle + " [" + st.status + "]")}</title>
          <rect x="${c.x}" y="${c.y}" width="${BOX_W}" height="${BOX_H}" rx="8" />
          <text x="${c.cx}" y="${c.y + 17}" text-anchor="middle" class="lh-node-num">${n.num}</text>
          <text x="${c.cx}" y="${c.y + 33}" text-anchor="middle" class="lh-node-title">${esc(shortTitle)}</text>
          ${dueDot}
        </g>`;
    });

    dagWrap.innerHTML = `
      <svg class="lh-dag-svg" viewBox="0 0 ${W} ${H}" xmlns="http://www.w3.org/2000/svg" aria-label="Граф зависимостей знаний K1-K35">
        <defs>
          <marker id="lh-arr" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse">
            <path d="M 0 1 L 10 5 L 0 9 z" class="lh-arr-muted" />
          </marker>
          <marker id="lh-arr-active" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
            <path d="M 0 1 L 10 5 L 0 9 z" class="lh-arr-accent" />
          </marker>
        </defs>
        ${labelsSvg}
        ${edgesSvg}
        ${nodesSvg}
      </svg>`;

    dagWrap.querySelectorAll("[data-lh-node]").forEach((g) => {
      const pick = () => {
        app.goalNum = g.dataset.lhNode;
        app.teachTopicNum = app.goalNum;
        app.teachStepIdx = 0;
        app.teachRevealed = false;
        goalSelect.value = app.goalNum;
        buildMeasureQueue();
        renderAll();
      };
      g.addEventListener("click", pick);
      g.addEventListener("keydown", (e) => {
        if (e.key === "Enter" || e.key === " ") {
          e.preventDefault();
          pick();
        }
      });
    });
  }

  // ===== Step 1: MEASURE =====
  function buildMeasureQueue() {
    const ancestors = getAncestorSubgraph(app.goalNum);
    const target = NODE_BY_NUM[app.goalNum];
    const q = [];

    // 1. Add 1 probe from each unmastered direct prerequisite (detect upstream gaps!)
    for (const depNum of target.deps) {
      const depSt = getNodeState(app.graph, depNum);
      if (depSt.status !== "mastered") {
        const depNode = NODE_BY_NUM[depNum];
        if (depNode.probes[0]) {
          q.push({ topicNum: depNum, probeIdx: 0, isPrereq: true, probe: depNode.probes[0] });
        }
      }
    }

    // 2. Add up to 4 probes from the target topic itself
    target.probes.slice(0, 4).forEach((p, idx) => {
      q.push({ topicNum: target.num, probeIdx: idx, isPrereq: false, probe: p });
    });

    app.measureQueue = q;
    app.measureIdx = 0;
    app.measureRevealed = false;
  }

  function renderMeasure() {
    if (!app.measureQueue.length) buildMeasureQueue();
    const goal = NODE_BY_NUM[app.goalNum];

    if (app.measureIdx >= app.measureQueue.length) {
      const plan = getAncestorSubgraph(app.goalNum);
      const gaps = plan.filter((num) => getNodeState(app.graph, num).status === "gap");
      workspace.innerHTML = `
        <div class="lh-panel">
          <span class="pill pill-green">Диагностика завершена · ${goal.num}</span>
          <h3>Карта понимания для «${esc(goal.num)}: ${esc(goal.title)}» обновлена</h3>
          <p class="muted">
            ${
              gaps.length
                ? `Найдены пробелы в узлах: <strong>${gaps.join(", ")}</strong>. Перейди на шаг <strong>2. Plan (DAG)</strong>, чтобы закрыть их строго по порядку зависимостей.`
                : `Критичных пробелов не обнаружено! Можно переходить к углублённому разбору <strong>3. Teach</strong> или сразу к смешанной практике <strong>4. Practice</strong>.`
            }
          </p>
          <div class="lh-btn-row">
            <button type="button" class="btn btn-primary" data-lh-go="plan">Перейти к 2. Plan (DAG) &rarr;</button>
            <button type="button" class="btn" data-lh-go="teach">Перейти к 3. Teach</button>
            <button type="button" class="btn" id="lhMeasureRestart">Пройти диагностику заново</button>
          </div>
        </div>`;
      workspace.querySelector("#lhMeasureRestart")?.addEventListener("click", () => {
        buildMeasureQueue();
        renderWorkspace();
      });
      bindGoButtons();
      return;
    }

    const item = app.measureQueue[app.measureIdx];
    const tNode = NODE_BY_NUM[item.topicNum];
    const badge = item.isPrereq
      ? `<span class="pill pill-amber">Проверка пререквизита · ${tNode.num} (${esc(tNode.title)})</span>`
      : `<span class="pill pill-blue">Диагностика цели · ${tNode.num} (${esc(tNode.title)})</span>`;

    workspace.innerHTML = `
      <div class="lh-panel">
        <div class="lh-panel-head">
          <div>${badge}</div>
          <span class="muted tabular">Вопрос ${app.measureIdx + 1} из ${app.measureQueue.length}</span>
        </div>

        <h3 class="lh-question">${esc(item.probe.q)}</h3>
        <p class="muted" style="margin-top:-4px;font-size:13px;">Контекст-крючок: <code>${esc(item.probe.trigger)}</code></p>

        <div class="lh-think-box">
          <div class="lh-think-head">
            <label for="lhMeasureInput"><strong>Рассуждение вслух (Think out loud):</strong> напиши свой ответ, догадки и сомнения ДО открытия эталона</label>
            <button type="button" class="btn lh-mic-btn" id="lhMicBtn" title="Голосовой ввод (если поддерживается браузером)">&#127908; Диктовка</button>
          </div>
          <textarea id="lhMeasureInput" class="lh-textarea" rows="4" placeholder="Например: сначала я проверяю..., риск здесь в том, что..., поэтому применяем..."></textarea>
        </div>

        <div class="lh-btn-row" id="lhMeasureActions">
          <button type="button" class="btn btn-primary" id="lhRevealMeasure">Проверить ответ (0 токенов)</button>
          <button type="button" class="btn" id="lhSkipMeasure">Не знаю — показать разбор</button>
        </div>

        <div id="lhMeasureFeedback" hidden></div>
      </div>`;

    bindDictation("lhMicBtn", "lhMeasureInput");

    const showFeedback = (skipped) => {
      const inputEl = document.getElementById("lhMeasureInput");
      const userText = skipped ? "" : (inputEl?.value || "").trim();
      const { matched, missed } = analyzeKeywords(userText, item.probe.kw);
      const fb = document.getElementById("lhMeasureFeedback");
      const actions = document.getElementById("lhMeasureActions");
      if (actions) actions.hidden = true;

      const kwHtml = `
        <div class="lh-kw-row">
          ${matched.map((k) => `<span class="pill pill-green">&#10003; ${esc(k)}</span>`).join("")}
          ${missed.map((k) => `<span class="pill pill-amber">Упущено: ${esc(k)}</span>`).join("")}
        </div>`;

      fb.innerHTML = `
        <div class="lh-reveal-card">
          <div class="lh-reveal-label">Ключевые маркеры в твоём ответе (${matched.length} из ${item.probe.kw.length})</div>
          ${kwHtml}
          <div class="lh-reveal-label" style="margin-top:12px;">Вектор сильного Senior-ответа</div>
          <p class="lh-ref-answer">${esc(item.probe.a)}</p>
          <div class="lh-ai-row">
            <button type="button" class="btn" id="lhAiCritiqueBtn">Разобрать мой ответ с AI-ментором (опционально)</button>
            <a class="btn" href="${tNode.href}" target="_blank" rel="noopener">Открыть конспект ${tNode.num} &#8599;</a>
          </div>
          <div id="lhAiOutput" class="lh-ai-output" hidden></div>
          <div class="lh-grade-bar">
            <span class="muted" style="font-size:13px;">Честная фиксация в Графе знаний:</span>
            <button type="button" class="btn lh-grade-gap" data-grade="gap">Пробел (нужно учить)</button>
            <button type="button" class="btn lh-grade-partial" data-grade="partial">Частично понял</button>
            <button type="button" class="btn btn-primary lh-grade-solid" data-grade="solid">Уверенно объясню &#10003;</button>
          </div>
        </div>`;
      fb.hidden = false;

      fb.querySelector("#lhAiCritiqueBtn")?.addEventListener("click", async (ev) => {
        const btn = ev.currentTarget;
        const out = fb.querySelector("#lhAiOutput");
        btn.disabled = true;
        out.hidden = false;
        out.textContent = "Запрашиваю разбор у подключённой модели…";
        try {
          const reply = await askAiMentor(item.probe.q, userText, item.probe.a, `${tNode.num}: ${tNode.title}`);
          out.textContent = reply;
        } catch (err) {
          out.textContent = err.message;
        } finally {
          btn.disabled = false;
        }
      });

      fb.querySelectorAll("[data-grade]").forEach((btn) => {
        btn.addEventListener("click", () => {
          const grade = btn.dataset.grade;
          const st = getNodeState(app.graph, item.topicNum);
          st.probeScores[item.probeIdx] = grade;
          if (userText.length >= 10) {
            st.notes.push({
              ts: Date.now(),
              kind: "measure",
              q: item.probe.q,
              text: userText,
              grade,
            });
            if (st.notes.length > 15) st.notes = st.notes.slice(-15);
          }
          app.graph[item.topicNum] = st;
          recomputeNodeStatus(app.graph, item.topicNum);
          app.measureIdx += 1;
          renderStats();
          renderDag();
          renderWorkspace();
        });
      });
    };

    document.getElementById("lhRevealMeasure")?.addEventListener("click", () => showFeedback(false));
    document.getElementById("lhSkipMeasure")?.addEventListener("click", () => showFeedback(true));
  }

  // ===== Step 2: PLAN (DAG) =====
  function renderPlan() {
    const chain = getAncestorSubgraph(app.goalNum);
    const goal = NODE_BY_NUM[app.goalNum];

    const nextToStudy =
      chain.find((num) => getNodeState(app.graph, num).status === "gap") ||
      chain.find((num) => getNodeState(app.graph, num).status !== "mastered") ||
      app.goalNum;

    const statusBadge = {
      unmeasured: ["pill-purple", "Не проверено"],
      gap: ["pill-red", "Пробел — закрыть сначала"],
      learning: ["pill-blue", "В процессе"],
      mastered: ["pill-green", "Освоено ✓"],
    };

    const rowsHtml = chain
      .map((num, idx) => {
        const n = NODE_BY_NUM[num];
        const st = getNodeState(app.graph, num);
        const [pCls, pLbl] = statusBadge[st.status];
        const isNext = num === nextToStudy;
        const depsLbl = n.deps.length ? `Зависит от: ${n.deps.join(", ")}` : "Корневая база (без пререквизитов)";
        return `
          <div class="lh-plan-row ${isNext ? "lh-plan-next" : ""}">
            <div class="lh-plan-left">
              <span class="lh-plan-idx">${idx + 1}</span>
              <div>
                <div class="lh-plan-title">
                  <strong>${n.num}. ${esc(n.title)}</strong>
                  <span class="pill ${pCls}">${pLbl}</span>
                  ${isNext ? `<span class="pill pill-amber">Рекомендуемый шаг</span>` : ""}
                </div>
                <div class="muted" style="font-size:12.5px;">${esc(depsLbl)} · Шагов Teach: ${(st.stepDone || []).length}/${n.steps.length}</div>
              </div>
            </div>
            <div class="lh-plan-actions">
              <button type="button" class="btn btn-primary" data-plan-teach="${num}">Учить (Teach)</button>
              <button type="button" class="btn" data-plan-measure="${num}">Диагностика</button>
              <a class="btn" href="${n.href}">Конспект</a>
            </div>
          </div>`;
      })
      .join("");

    workspace.innerHTML = `
      <div class="lh-panel">
        <div class="lh-panel-head">
          <div>
            <span class="pill pill-purple">Адаптивный DAG-план · ${chain.length} узлов до цели</span>
            <h3 style="margin:6px 0 0;">Маршрут зависимостей к «${goal.num}: ${esc(goal.title)}»</h3>
          </div>
          <button type="button" class="btn btn-primary" data-plan-teach="${nextToStudy}">Начать с ${nextToStudy} &rarr;</button>
        </div>
        <p class="muted" style="margin-top:0;">Граф отсортирован топологически: каждый следующий узел опирается строго на уже закрытые пререквизиты выше.</p>
        <div class="lh-plan-list">${rowsHtml}</div>
      </div>`;

    workspace.querySelectorAll("[data-plan-teach]").forEach((btn) => {
      btn.addEventListener("click", () => {
        app.teachTopicNum = btn.dataset.planTeach;
        app.teachStepIdx = 0;
        app.teachRevealed = false;
        switchTab("teach");
      });
    });
    workspace.querySelectorAll("[data-plan-measure]").forEach((btn) => {
      btn.addEventListener("click", () => {
        app.goalNum = btn.dataset.planMeasure;
        goalSelect.value = app.goalNum;
        buildMeasureQueue();
        switchTab("measure");
      });
    });
  }

  // ===== Step 3: TEACH (Predict -> Explain -> Verify) =====
  function renderTeach() {
    const node = NODE_BY_NUM[app.teachTopicNum] || NODE_BY_NUM[app.goalNum];
    const st = getNodeState(app.graph, node.num);

    if (app.teachStepIdx >= node.steps.length) {
      workspace.innerHTML = `
        <div class="lh-panel">
          <span class="pill pill-green">Урок пройден · ${node.num}</span>
          <h3>Все ${node.steps.length} шагов темы «${esc(node.title)}» разобраны!</h3>
          <p class="muted">Теперь закрепи понимание в боевой практике без подсказки названия темы (4. Practice) или проверь следующий узел в 2. Plan.</p>
          <div class="lh-btn-row">
            <button type="button" class="btn btn-primary" data-lh-go="practice">Закрепить на практике (4. Practice) &rarr;</button>
            <button type="button" class="btn" data-lh-go="plan">Вернуться к 2. Plan (DAG)</button>
            <a class="btn" href="${node.href}">Открыть полный конспект ${node.num}</a>
          </div>
        </div>`;
      bindGoButtons();
      return;
    }

    const step = node.steps[app.teachStepIdx];
    const isDone = (st.stepDone || []).includes(app.teachStepIdx);
    const refsHtml = (node.refs || [])
      .map(
        ([name, url]) =>
          `<a class="story-ref-chip" href="${url}" target="_blank" rel="noopener noreferrer">&#128196; ${esc(name)}</a>`
      )
      .join("");

    workspace.innerHTML = `
      <div class="lh-panel">
        <div class="lh-panel-head">
          <div>
            <span class="pill pill-blue">Teach · ${node.num}: ${esc(node.title)}</span>
            ${isDone ? `<span class="pill pill-green">Шаг пройден ✓</span>` : ""}
          </div>
          <span class="muted tabular">Шаг ${app.teachStepIdx + 1} из ${node.steps.length}</span>
        </div>

        <h3 style="margin:8px 0 6px;">${esc(step.title)}</h3>
        <div class="thought-flow" style="margin:8px 0 14px;">
          <div class="thought-flow-title">Активное предсказание (перед чтением)</div>
          <p style="margin:0;">${esc(step.prompt)}</p>
        </div>

        <div class="lh-think-box">
          <div class="lh-think-head">
            <label for="lhTeachInput"><strong>Сформулируй свою модель понимания:</strong></label>
            <button type="button" class="btn lh-mic-btn" id="lhTeachMic">&#127908; Диктовка</button>
          </div>
          <textarea id="lhTeachInput" class="lh-textarea" rows="3" placeholder="Напиши 2–3 предложения своими словами, чтобы мозг активно извлёк связи…"></textarea>
        </div>

        <div class="lh-btn-row" id="lhTeachRevealRow">
          <button type="button" class="btn btn-primary" id="lhTeachRevealBtn">Открыть разбор и сверить термины</button>
          <button type="button" class="btn" id="lhTeachPrevBtn" ${app.teachStepIdx === 0 ? "disabled" : ""}>&larr; Назад</button>
          <a class="btn" href="${node.href}" target="_blank" rel="noopener">Полный конспект &#8599;</a>
        </div>

        <div id="lhTeachExplanation" hidden></div>
      </div>`;

    bindDictation("lhTeachMic", "lhTeachInput");

    document.getElementById("lhTeachPrevBtn")?.addEventListener("click", () => {
      app.teachStepIdx = Math.max(0, app.teachStepIdx - 1);
      renderWorkspace();
    });

    document.getElementById("lhTeachRevealBtn")?.addEventListener("click", () => {
      const userText = (document.getElementById("lhTeachInput")?.value || "").trim();
      const { matched, missed } = analyzeKeywords(userText, step.keywords);
      document.getElementById("lhTeachRevealRow").hidden = true;
      const box = document.getElementById("lhTeachExplanation");

      box.innerHTML = `
        <div class="lh-reveal-card">
          ${
            step.keywords.length
              ? `<div class="lh-reveal-label">Опорные термины (${matched.length} / ${step.keywords.length})</div>
                 <div class="lh-kw-row">
                   ${matched.map((k) => `<span class="pill pill-green">&#10003; ${esc(k)}</span>`).join("")}
                   ${missed.map((k) => `<span class="pill pill-amber">Обрати внимание: ${esc(k)}</span>`).join("")}
                 </div>`
              : ""
          }
          <div class="lh-reveal-label" style="margin-top:12px;">Объяснение (пошаговая логика для интервью)</div>
          <p class="lh-ref-answer">${esc(step.explain)}</p>
          ${refsHtml ? `<div class="lh-reveal-label" style="margin-top:10px;">Реальный код в ProductsFlow</div><div class="story-refs">${refsHtml}</div>` : ""}
          <div class="lh-grade-bar">
            <button type="button" class="btn lh-grade-gap" id="lhStepConfused">Есть путаница (отметить пробел)</button>
            <button type="button" class="btn btn-primary lh-grade-solid" id="lhStepClear">Понятно, идти дальше &rarr;</button>
          </div>
        </div>`;
      box.hidden = false;

      const finishStep = (understood) => {
        const curSt = getNodeState(app.graph, node.num);
        if (understood) {
          if (!curSt.stepDone.includes(app.teachStepIdx)) curSt.stepDone.push(app.teachStepIdx);
        } else {
          curSt.status = "gap";
        }
        if (userText.length >= 10) {
          curSt.notes.push({
            ts: Date.now(),
            kind: "teach",
            q: step.title,
            text: userText,
            grade: understood ? "solid" : "gap",
          });
        }
        app.graph[node.num] = curSt;
        recomputeNodeStatus(app.graph, node.num);
        if (!understood) {
          app.graph[node.num].status = "gap";
          saveGraph(app.graph);
        }
        app.teachStepIdx += 1;
        renderStats();
        renderDag();
        renderWorkspace();
      };

      box.querySelector("#lhStepClear")?.addEventListener("click", () => finishStep(true));
      box.querySelector("#lhStepConfused")?.addEventListener("click", () => finishStep(false));
    });
  }

  // ===== Step 4: PRACTICE (Interleaved Recall without naming the topic!) =====
  function buildPracticeQueue() {
    // Priority: 1) Due for spaced repetition, 2) Gaps, 3) Ancestors of current goal, 4) Random mix
    const candidates = [];
    const seen = new Set();

    function pushTopicProbes(num, reason, maxTake) {
      const n = NODE_BY_NUM[num];
      if (!n) return;
      n.probes.slice(0, maxTake).forEach((p, idx) => {
        const key = `${num}:${idx}`;
        if (!seen.has(key)) {
          seen.add(key);
          candidates.push({ topicNum: num, probeIdx: idx, reason, probe: p });
        }
      });
    }

    NODES.forEach((n) => {
      const st = getNodeState(app.graph, n.num);
      if (isDueForReview(st)) pushTopicProbes(n.num, "Интервальное повторение", 2);
    });
    NODES.forEach((n) => {
      const st = getNodeState(app.graph, n.num);
      if (st.status === "gap") pushTopicProbes(n.num, "Закрытие пробела", 2);
    });
    getAncestorSubgraph(app.goalNum).forEach((num) => pushTopicProbes(num, "Смешанная практика по пути DAG", 1));

    // Shuffle for genuine interleaved recall (without topic cue!)
    for (let i = candidates.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      [candidates[i], candidates[j]] = [candidates[j], candidates[i]];
    }

    app.practiceQueue = candidates.slice(0, 8);
    app.practiceIdx = 0;
  }

  function renderPractice() {
    if (!app.practiceQueue.length) buildPracticeQueue();

    if (app.practiceIdx >= app.practiceQueue.length) {
      workspace.innerHTML = `
        <div class="lh-panel">
          <span class="pill pill-green">Сессия практики завершена</span>
          <h3>Отличная тренировка активного воспроизведения!</h3>
          <p class="muted">Интервалы повторения (Spaced Repetition) и статусы узлов в Графе знаний обновлены.</p>
          <div class="lh-btn-row">
            <button type="button" class="btn btn-primary" id="lhPracticeNew">Собрать новую пачку задач (8)</button>
            <button type="button" class="btn" data-lh-go="knowledge">Посмотреть мой Граф и заметки</button>
          </div>
        </div>`;
      workspace.querySelector("#lhPracticeNew")?.addEventListener("click", () => {
        buildPracticeQueue();
        renderWorkspace();
      });
      bindGoButtons();
      return;
    }

    const item = app.practiceQueue[app.practiceIdx];
    const tNode = NODE_BY_NUM[item.topicNum];

    workspace.innerHTML = `
      <div class="lh-panel">
        <div class="lh-panel-head">
          <span class="pill pill-amber">Слепая практика · ${esc(item.reason)} (тема скрыта до ответа!)</span>
          <span class="muted tabular">Задача ${app.practiceIdx + 1} из ${app.practiceQueue.length}</span>
        </div>

        <h3 class="lh-question">${esc(item.probe.q)}</h3>

        <div class="lh-think-box">
          <div class="lh-think-head">
            <label for="lhPracticeInput"><strong>Как бы ты ответил на реальном собеседовании?</strong></label>
            <button type="button" class="btn lh-mic-btn" id="lhPracticeMic">&#127908; Диктовка</button>
          </div>
          <textarea id="lhPracticeInput" class="lh-textarea" rows="4" placeholder="Вспомни механизм и компромисс без подсказки названия главы…"></textarea>
        </div>

        <div class="lh-btn-row" id="lhPracticeAct">
          <button type="button" class="btn btn-primary" id="lhPracticeCheck">Сверить с эталоном</button>
        </div>
        <div id="lhPracticeFb" hidden></div>
      </div>`;

    bindDictation("lhPracticeMic", "lhPracticeInput");

    document.getElementById("lhPracticeCheck")?.addEventListener("click", () => {
      const userText = (document.getElementById("lhPracticeInput")?.value || "").trim();
      const { matched, missed } = analyzeKeywords(userText, item.probe.kw);
      document.getElementById("lhPracticeAct").hidden = true;
      const fb = document.getElementById("lhPracticeFb");

      fb.innerHTML = `
        <div class="lh-reveal-card">
          <div class="lh-reveal-label">Источник темы: <a href="${tNode.href}" target="_blank" rel="noopener">${tNode.num}. ${esc(tNode.title)} &#8599;</a> · Крючок: <code>${esc(item.probe.trigger)}</code></div>
          <div class="lh-kw-row" style="margin-top:8px;">
            ${matched.map((k) => `<span class="pill pill-green">&#10003; ${esc(k)}</span>`).join("")}
            ${missed.map((k) => `<span class="pill pill-amber">Упущено: ${esc(k)}</span>`).join("")}
          </div>
          <div class="lh-reveal-label" style="margin-top:12px;">Эталонный ответ</div>
          <p class="lh-ref-answer">${esc(item.probe.a)}</p>
          <div class="lh-grade-bar">
            <span class="muted" style="font-size:13px;">Интервал повторения:</span>
            <button type="button" class="btn lh-grade-gap" data-pgrade="gap">Забыл (повторить сегодня)</button>
            <button type="button" class="btn lh-grade-partial" data-pgrade="partial">Тяжело (+1 день)</button>
            <button type="button" class="btn btn-primary lh-grade-solid" data-pgrade="solid">Легко вспомнил (+3..14 дн) &#10003;</button>
          </div>
        </div>`;
      fb.hidden = false;

      fb.querySelectorAll("[data-pgrade]").forEach((btn) => {
        btn.addEventListener("click", () => {
          const g = btn.dataset.pgrade;
          const st = getNodeState(app.graph, item.topicNum);
          st.probeScores[item.probeIdx] = g;
          if (g === "solid") {
            st.reviews = (st.reviews || 0) + 1;
            const days = [1, 3, 7, 14, 30][Math.min(st.reviews, 4)];
            st.nextReviewAt = Date.now() + days * 86400_000;
          } else if (g === "partial") {
            st.nextReviewAt = Date.now() + 86400_000;
          } else {
            st.reviews = 0;
            st.nextReviewAt = Date.now();
          }
          if (userText.length >= 10) {
            st.notes.push({ ts: Date.now(), kind: "practice", q: item.probe.q, text: userText, grade: g });
          }
          app.graph[item.topicNum] = st;
          recomputeNodeStatus(app.graph, item.topicNum);
          app.practiceIdx += 1;
          renderStats();
          renderDag();
          renderWorkspace();
        });
      });
    });
  }

  // ===== Tab 5: Persistent Knowledge Graph + Export/Import + Optional BYOK/Ollama =====
  function renderKnowledge() {
    const aiCfg = loadAiCfg();
    const notesList = [];
    NODES.forEach((n) => {
      const st = getNodeState(app.graph, n.num);
      (st.notes || []).forEach((note) => {
        notesList.push({ num: n.num, title: n.title, ...note });
      });
    });
    notesList.sort((a, b) => (b.ts || 0) - (a.ts || 0));

    const notesHtml = notesList.length
      ? notesList
          .slice(0, 30)
          .map(
            (n) => `
            <div class="lh-note-item">
              <div class="lh-note-head">
                <strong>${n.num}. ${esc(n.title)}</strong>
                <span class="pill ${n.grade === "solid" ? "pill-green" : n.grade === "gap" ? "pill-red" : "pill-amber"}">${esc(n.grade)}</span>
              </div>
              <div class="muted" style="font-size:12.5px;margin-bottom:4px;">${esc(n.q)}</div>
              <p style="margin:0;font-size:13.5px;">${esc(n.text)}</p>
            </div>`
          )
          .join("")
      : `<p class="muted">Пока нет сохранённых рассуждений. Пройди пару вопросов в <strong>1. Measure</strong> или <strong>3. Teach</strong> — твои цепочки мыслей сохранятся здесь локально.</p>`;

    workspace.innerHTML = `
      <div class="lh-panel">
        <h3>Локальный Граф знаний (0 токенов · всё хранится в твоём браузере)</h3>
        <div class="lh-btn-row" style="margin-bottom:16px;">
          <button type="button" class="btn btn-primary" id="lhExportBtn">Экспорт JSON</button>
          <label class="btn" style="cursor:pointer;">
            Импорт JSON <input type="file" id="lhImportInput" accept=".json" hidden />
          </label>
          <button type="button" class="btn" id="lhResetBtn">Сбросить прогресс</button>
        </div>

        <details class="reveal-details" style="margin-bottom:18px;">
          <summary>Опционально: подключить локальную Ollama или свой API-ключ (BYOK — выключено по умолчанию)</summary>
          <div class="reveal-body">
            <p class="muted" style="margin-top:0;">
              По умолчанию LearnHarness на сайте работает <strong>100% офлайн за 0 токенов</strong>.
              Если захочешь разбор своих развёрнутых ответов от AI-ментора, можешь подключить локальную Ollama (<code>http://localhost:11434/v1</code>) или любой OpenAI-compatible API. Ключ хранится только локально в <code>localStorage</code>.
            </p>
            <div class="lh-ai-form">
              <input type="url" id="lhAiBase" class="search-input" placeholder="Base URL (напр. http://localhost:11434/v1)" value="${esc(aiCfg.baseUrl || "")}" />
              <input type="text" id="lhAiModel" class="search-input" placeholder="Модель (напр. qwen2.5-coder:14b)" value="${esc(aiCfg.model || "")}" />
              <input type="password" id="lhAiKey" class="search-input" placeholder="API Key (для Ollama оставь пустым)" value="${esc(aiCfg.apiKey || "")}" />
              <button type="button" class="btn btn-primary" id="lhAiSaveBtn">Сохранить настройки AI</button>
            </div>
          </div>
        </details>

        <h4>Твои сохранённые рассуждения и пробелы (${notesList.length})</h4>
        <div class="lh-notes-list">${notesHtml}</div>
      </div>`;

    document.getElementById("lhExportBtn")?.addEventListener("click", () => {
      const blob = new Blob([JSON.stringify(app.graph, null, 2)], { type: "application/json" });
      const a = document.createElement("a");
      a.href = URL.createObjectURL(blob);
      a.download = "productsflow-knowledge-graph.json";
      a.click();
      URL.revokeObjectURL(a.href);
    });

    document.getElementById("lhImportInput")?.addEventListener("change", async (e) => {
      const file = e.target.files?.[0];
      if (!file) return;
      try {
        const parsed = JSON.parse(await file.text());
        if (parsed && typeof parsed === "object") {
          app.graph = parsed;
          saveGraph(app.graph);
          renderAll();
        }
      } catch {
        alert("Не удалось прочитать JSON-файл графа знаний.");
      }
    });

    document.getElementById("lhResetBtn")?.addEventListener("click", () => {
      if (!confirm("Сбросить весь локальный прогресс и заметки LearnHarness?")) return;
      app.graph = {};
      saveGraph(app.graph);
      buildMeasureQueue();
      renderAll();
    });

    document.getElementById("lhAiSaveBtn")?.addEventListener("click", (ev) => {
      saveAiCfg({
        baseUrl: document.getElementById("lhAiBase")?.value || "",
        model: document.getElementById("lhAiModel")?.value || "",
        apiKey: document.getElementById("lhAiKey")?.value || "",
      });
      ev.currentTarget.textContent = "Сохранено ✓";
      setTimeout(() => {
        ev.currentTarget.textContent = "Сохранить настройки AI";
      }, 1500);
    });
  }

  function bindDictation(btnId, textareaId) {
    const btn = document.getElementById(btnId);
    const ta = document.getElementById(textareaId);
    const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
    if (!btn || !ta) return;
    if (!SR) {
      btn.hidden = true;
      return;
    }
    let rec = null;
    btn.addEventListener("click", () => {
      if (rec) {
        rec.stop();
        rec = null;
        btn.textContent = "🎤 Диктовка";
        return;
      }
      rec = new SR();
      rec.lang = "ru-RU";
      rec.interimResults = false;
      btn.textContent = "⏹ Слушаю…";
      rec.onresult = (ev) => {
        const txt = Array.from(ev.results).map((r) => r[0].transcript).join(" ");
        ta.value = (ta.value ? ta.value + " " : "") + txt;
      };
      rec.onend = () => {
        rec = null;
        btn.textContent = "🎤 Диктовка";
      };
      rec.start();
    });
  }

  function bindGoButtons() {
    workspace.querySelectorAll("[data-lh-go]").forEach((btn) => {
      btn.addEventListener("click", () => switchTab(btn.dataset.lhGo));
    });
  }

  function switchTab(tab) {
    app.activeTab = tab;
    tabBtns.forEach((b) => {
      const on = b.dataset.lhTab === tab;
      b.classList.toggle("active", on);
      b.setAttribute("aria-selected", String(on));
    });
    if (tab === "practice" && !app.practiceQueue.length) buildPracticeQueue();
    renderWorkspace();
  }

  function renderWorkspace() {
    if (app.activeTab === "measure") renderMeasure();
    else if (app.activeTab === "plan") renderPlan();
    else if (app.activeTab === "teach") renderTeach();
    else if (app.activeTab === "practice") renderPractice();
    else renderKnowledge();
  }

  function renderAll() {
    renderStats();
    renderDag();
    renderWorkspace();
  }

  goalSelect.addEventListener("change", () => {
    app.goalNum = goalSelect.value;
    app.teachTopicNum = app.goalNum;
    app.teachStepIdx = 0;
    buildMeasureQueue();
    renderAll();
  });

  tabBtns.forEach((btn) => {
    btn.addEventListener("click", () => switchTab(btn.dataset.lhTab));
  });

  buildMeasureQueue();
  renderAll();
})();

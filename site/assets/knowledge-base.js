(function () {
  const FONT_KEY = "pf_kb_font_size";
  const WIDTH_KEY = "pf_kb_reader_width";

  function initReaderControls() {
    const reader = document.getElementById("kbReader");
    const shell = document.getElementById("kbShell");
    if (!reader) return;

    const fontBtns = document.querySelectorAll("[data-kb-font-set]");
    const widthBtns = document.querySelectorAll("[data-kb-width-set]");

    const applyFont = (size) => {
      const valid = ["sm", "md", "lg"].includes(size) ? size : "md";
      reader.setAttribute("data-kb-font", valid);
      localStorage.setItem(FONT_KEY, valid);
      fontBtns.forEach((b) => b.classList.toggle("active", b.dataset.kbFontSet === valid));
    };

    const applyWidth = (mode) => {
      const valid = mode === "wide" ? "wide" : "reading";
      if (shell) shell.classList.toggle("kb-wide", valid === "wide");
      localStorage.setItem(WIDTH_KEY, valid);
      widthBtns.forEach((b) => b.classList.toggle("active", b.dataset.kbWidthSet === valid));
    };

    applyFont(localStorage.getItem(FONT_KEY) || "md");
    applyWidth(localStorage.getItem(WIDTH_KEY) || "reading");

    fontBtns.forEach((btn) => {
      btn.addEventListener("click", () => applyFont(btn.dataset.kbFontSet));
    });

    widthBtns.forEach((btn) => {
      btn.addEventListener("click", () => applyWidth(btn.dataset.kbWidthSet));
    });
  }

  function initScrollSpyAndProgress() {
    const reader = document.getElementById("kbReader");
    if (!reader) return;

    const headings = Array.from(reader.querySelectorAll("h2[id], h3[id]"));
    const tocLinks = Array.from(document.querySelectorAll(".kb-toc-list a[href^='#']"));
    const progressFill = document.getElementById("kbProgressFill");
    const progressPct = document.getElementById("kbProgressPct");

    if (headings.length && tocLinks.length) {
      const setActive = (id) => {
        tocLinks.forEach((link) => {
          const isCurrent = link.getAttribute("href") === `#${id}`;
          link.classList.toggle("active", isCurrent);
        });
      };

      const onScroll = () => {
        const scrollTop = window.scrollY;
        const docHeight = document.documentElement.scrollHeight - window.innerHeight;
        const pct = docHeight > 0 ? Math.min(100, Math.max(0, Math.round((scrollTop / docHeight) * 100))) : 0;
        if (progressFill) progressFill.style.width = `${pct}%`;
        if (progressPct) progressPct.textContent = `${pct}%`;

        const offset = 110;
        let currentId = headings[0].id;
        for (const h of headings) {
          if (h.getBoundingClientRect().top <= offset) {
            currentId = h.id;
          } else {
            break;
          }
        }
        setActive(currentId);
      };

      window.addEventListener("scroll", onScroll, { passive: true });
      onScroll();
    }
  }

  function initHubFilter() {
    const search = document.getElementById("kbHubSearch");
    const cards = Array.from(document.querySelectorAll(".kb-doc-card"));
    const catBtns = Array.from(document.querySelectorAll("[data-kb-cat]"));
    const levelBtns = Array.from(document.querySelectorAll("[data-kb-level]"));
    const countEl = document.getElementById("kbHubCount");
    if (!cards.length) return;

    let activeCat = "all";
    let activeLevel = "all";

    const apply = () => {
      const q = (search ? search.value : "").trim().toLowerCase();
      let visible = 0;
      cards.forEach((card) => {
        const catOk = activeCat === "all" || card.dataset.kbCategory === activeCat;
        const levelOk = activeLevel === "all" || card.dataset.kbLevel === activeLevel;
        const textOk = !q || card.textContent.toLowerCase().includes(q);
        const match = catOk && levelOk && textOk;
        card.classList.toggle("hidden-by-filter", !match);
        if (match) visible++;
      });
      if (countEl) {
        countEl.textContent = `Показано конспектов: ${visible} из ${cards.length}`;
      }
    };

    catBtns.forEach((btn) => {
      btn.addEventListener("click", () => {
        catBtns.forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeCat = btn.dataset.kbCat || "all";
        apply();
      });
    });

    levelBtns.forEach((btn) => {
      btn.addEventListener("click", () => {
        levelBtns.forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        activeLevel = btn.dataset.kbLevel || "all";
        apply();
      });
    });

    if (search) search.addEventListener("input", apply);
    apply();
  }

  document.addEventListener("DOMContentLoaded", () => {
    initReaderControls();
    initScrollSpyAndProgress();
    initHubFilter();
  });
})();

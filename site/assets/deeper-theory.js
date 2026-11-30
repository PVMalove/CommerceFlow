(function () {
  const byId = id => document.getElementById(id);
  const number = new Intl.NumberFormat("ru-RU");
  const percent = new Intl.NumberFormat("ru-RU", { style: "percent", maximumFractionDigits: 1 });
  const rate = byId("consumer-rate");
  const errors = byId("error-rate");

  function renderQueue() {
    const initial = 90000;
    const arrivals = 700;
    const consumption = Number(rate.value);
    const net = consumption - arrivals;
    byId("consumer-rate-value").value = number.format(consumption);
    rate.setAttribute("aria-valuetext", number.format(consumption) + " событий в секунду");

    for (const minute of [0, 2, 5]) {
      const id = "queue-minute-" + minute;
      const remaining = Math.max(0, initial - net * minute * 60);
      byId(id).value = remaining;
      byId(id + "-value").value = number.format(remaining);
    }

    let verdict = "Очередь сохраняет текущий размер.";
    if (net > 0) verdict = "Очередь уйдёт за " + number.format(Math.ceil(initial / net)) + " с.";
    if (net < 0) verdict = "Очередь растёт на " + number.format(-net) + " событий/с.";
    byId("queue-verdict").textContent = verdict;
  }

  function renderSlo() {
    const tenthsOfPercent = Number(errors.value);
    const label = percent.format(tenthsOfPercent / 1000);
    byId("error-rate-value").value = label;
    byId("observed-errors").value = tenthsOfPercent;
    byId("observed-value").value = label;
    errors.setAttribute("aria-valuetext", label);
    // Each step is one tenth of a percent, equal to the allowed error rate.
    byId("burn-verdict").textContent = "Burn rate " + number.format(tenthsOfPercent) + "×.";
  }

  rate.addEventListener("input", renderQueue);
  errors.addEventListener("input", renderSlo);
  renderQueue();
  renderSlo();
})();

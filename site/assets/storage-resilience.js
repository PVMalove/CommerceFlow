(function () {
  const get = id => document.getElementById(id);
  const number = new Intl.NumberFormat("ru-RU");
  const publishRate = get("publish-rate");
  const replicaCount = get("replica-count");

  function setBar(id, value) {
    get(id).value = value;
    get(id + "-value").value = number.format(value);
  }

  function renderQueue() {
    const arrival = 600;
    const initial = arrival * 120;
    const publish = Number(publishRate.value);
    const net = publish - arrival;

    get("publish-rate-value").value = number.format(publish);
    setBar("queue-now", initial);
    setBar("queue-two", Math.max(0, initial - net * 120));
    setBar("queue-ten", Math.max(0, initial - net * 600));

    let result = "Очередь остаётся прежней. Публикация равна входящему потоку.";
    if (net > 0) {
      const seconds = Math.ceil(initial / net);
      const minutes = Math.floor(seconds / 60);
      const remainingSeconds = seconds % 60;
      result = "Очередь уйдёт за " + minutes + " мин" + (remainingSeconds ? " " + remainingSeconds + " с." : ".");
    }
    if (net < 0) {
      result = "Очередь продолжит расти на " + number.format(-net) + " событий/с.";
    }
    get("queue-result").textContent = result;
  }

  function renderCache() {
    const replicas = Number(replicaCount.value);
    const requests = replicas * 20;

    get("replica-count-value").value = number.format(replicas);
    setBar("cache-raw", requests);
    setBar("cache-local", replicas);
    setBar("cache-cluster", 1);
    get("cache-result").textContent =
      "Загрузки источника при одном холодном ключе — " + number.format(requests) + ", " + replicas + " или 1.";
  }

  publishRate.addEventListener("input", renderQueue);
  replicaCount.addEventListener("input", renderCache);
  renderQueue();
  renderCache();
})();

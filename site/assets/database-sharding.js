(function () {
  const categorySelect = document.getElementById("category-query");
  const targetNodes = document.querySelectorAll("[data-shard-node]");
  const routeResult = document.getElementById("route-result");
  const routeSql = document.getElementById("route-sql");
  const routePlan = document.getElementById("route-plan");

  const routes = {
    books: { shard: "featured", partition: "catalog_cards_books" },
    electronics: { shard: "featured", partition: "catalog_cards_electronics" },
    clothing: { shard: "other", partition: "catalog_cards_clothing" },
    garden: { shard: "other", partition: "catalog_cards_other" },
  };

  function renderRoute() {
    const category = categorySelect.value;
    const route = routes[category];

    const activeLabel = route ? `Читает ${route.partition}` : "Читает локальные партиции";

    for (const node of targetNodes) {
      const selected = !route || node.dataset.shardNode === route.shard;
      node.classList.toggle("is-target", selected);
      node.querySelector("[data-shard-state]").textContent = selected ? activeLabel : "Пропущен";
    }

    routeResult.textContent = route
      ? "Один шард и одна локальная партиция."
      : "Оба шарда. Ключ для отсечения партиций отсутствует.";
    const where = route ? `\nWHERE category = '${category}'` : "";
    routeSql.textContent =
      `EXPLAIN (VERBOSE, COSTS OFF)\nSELECT product_id\nFROM catalog_category_shards.catalog_product_cards${where};`;
    routePlan.textContent = route
      ? `Foreign Scan on cards_${route.shard}. На самом шарде запрос ограничивается ${route.partition}.`
      : "Append объединяет Foreign Scan по cards_featured и cards_other.";
  }

  const hotShare = document.getElementById("hot-share");
  const hotPercent = document.getElementById("hot-percent");
  const featuredBar = document.getElementById("featured-bar");
  const otherBar = document.getElementById("other-bar");
  const trafficResult = document.getElementById("traffic-result");

  function renderTraffic() {
    const total = 1000;
    const hot = Number(hotShare.value);
    const electronics = total * hot / 100;
    const featured = Math.round(electronics + (total - electronics) / 4);
    const other = total - featured;

    hotPercent.value = `${hot}%`;
    featuredBar.style.setProperty("--share", `${featured / 10}%`);
    otherBar.style.setProperty("--share", `${other / 10}%`);
    trafficResult.textContent = `postgres-featured — ${featured} RPS · postgres-other — ${other} RPS`;
  }

  categorySelect.addEventListener("change", renderRoute);
  hotShare.addEventListener("input", renderTraffic);
  renderRoute();
  renderTraffic();
})();

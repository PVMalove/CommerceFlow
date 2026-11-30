def r2(x): (((x // 0) * 100 | round) / 100);
def kb(x): (((x // 0) / 1024 * 10 | round) / 10);
def collect_checks(g):
  ((g.checks // {}) | to_entries | map(.value))
  + ((g.groups // {}) | to_entries | map(collect_checks(.value)) | add // []);

(.metrics.http_reqs.count // 0) as $reqs |
r2(.metrics.http_reqs.rate // 0) as $rps |
r2((.metrics.http_req_failed.value // 0) * 100) as $errPct |
(.metrics.http_req_failed.passes // 0) as $errCnt |
r2((.metrics.checks.value // 0) * 100) as $chkPct |
r2(.metrics.http_req_duration.med // 0) as $p50 |
r2(.metrics.http_req_duration["p(95)"] // 0) as $p95 |
r2(.metrics.http_req_duration["p(99)"] // .metrics.http_req_duration.max // 0) as $p99 |
kb(.metrics.data_received.count // 0) as $rxKb |
kb(.metrics.data_sent.count // 0) as $txKb |

(if $exitCode == "0" then
  "<span class=\"pf-badge pf-badge-pass\">SLO PASSED</span>"
 else
  "<span class=\"pf-badge pf-badge-fail\">SLO FAILED (exit " + $exitCode + ")</span>"
 end) as $badge |

(if $errPct > 1 then "pf-bad" elif $errPct > 0 then "pf-warn" else "pf-ok" end) as $errCls |
(if $chkPct >= 99 then "pf-ok" elif $chkPct >= 90 then "pf-warn" else "pf-bad" end) as $chkCls |
(if $p95 <= 100 then "pf-ok" elif $p95 <= 250 then "pf-warn" else "pf-bad" end) as $latCls |

(collect_checks(.root_group) | map(
  ((.passes // 0) + (.fails // 0)) as $tot |
  (if $tot > 0 then (((.passes // 0) * 1000 / $tot | round) / 10) else 0 end) as $pct |
  "<tr><td>" + .name + "</td><td>"
  + "<span class=\"pf-bar-bg\"><span class=\"pf-bar-fill\" style=\"width:" + ($pct|tostring) + "%\"></span></span>"
  + ($pct|tostring) + "%</td>"
  + "<td class=\"pf-ok\">" + ((.passes // 0)|tostring) + "</td>"
  + "<td class=\"" + (if (.fails // 0) > 0 then "pf-bad" else "pf-ok" end) + "\">" + ((.fails // 0)|tostring) + "</td></tr>"
) | join("")) as $checksRows |

(.metrics | to_entries
  | map(select(.key | startswith("http_req_duration")))
  | map(
      "<tr><td><code>" + .key + "</code></td>"
      + "<td>" + (r2(.value.avg)|tostring) + "</td>"
      + "<td>" + (r2(.value.med)|tostring) + "</td>"
      + "<td>" + (r2(.value["p(95)"])|tostring) + "</td>"
      + "<td>" + (r2(.value.max)|tostring) + "</td></tr>"
    ) | join("")) as $latRows |

(.metrics | to_entries
  | map(select(.value.thresholds != null))
  | map(.key as $m | (.value.thresholds | to_entries | map(
      "<tr><td><code>" + $m + "</code></td><td><code>" + .key + "</code></td><td>"
      + (if .value == false then "<span class=\"pf-badge pf-badge-pass\">PASS</span>"
         else "<span class=\"pf-badge pf-badge-fail\">FAIL</span>" end)
      + "</td></tr>"
    )) | join("")) | join("")) as $thrRows |

"<div class=\"pf-card\">"
+ "<div class=\"pf-header\">"
+   "<div>" + $badge + " &nbsp;<b>" + $script + "</b> &nbsp;&middot;&nbsp; <code>" + $baseUrl + "</code> &nbsp;&middot;&nbsp; " + $vus + " VUs &times; " + $dur + " (" + $envName + ")</div>"
+   "<div class=\"pf-links\">"
+     "<a class=\"pf-link\" href=\"" + $buildUrl + "stages\">Этапы и логи</a>"
+     "<a class=\"pf-link\" href=\"http://localhost:" + $gPort + "/d/productsflow-k6-loadtest\" target=\"_blank\">Grafana k6</a>"
+     "<a class=\"pf-link\" href=\"http://localhost:" + $gPort + "/d/productsflow-fleet-health\" target=\"_blank\">Fleet Health</a>"
+     "<a class=\"pf-link\" href=\"http://localhost:" + $gPort + "/d/productsflow-logs-traces\" target=\"_blank\">Loki / Tempo</a>"
+   "</div>"
+ "</div>"
+ "<div class=\"pf-kpi-grid\">"
+   "<div class=\"pf-kpi\"><div class=\"pf-kpi-label\">Requests</div><div class=\"pf-kpi-value\">" + ($reqs|tostring) + "</div><div class=\"pf-kpi-sub\">" + $vus + " VUs &times; " + $dur + "</div></div>"
+   "<div class=\"pf-kpi\"><div class=\"pf-kpi-label\">Throughput</div><div class=\"pf-kpi-value\">" + ($rps|tostring) + " <span style=\"font-size:12px;font-weight:400\">RPS</span></div><div class=\"pf-kpi-sub\">RX " + ($rxKb|tostring) + " KB / TX " + ($txKb|tostring) + " KB</div></div>"
+   "<div class=\"pf-kpi\"><div class=\"pf-kpi-label\">Error Rate</div><div class=\"pf-kpi-value " + $errCls + "\">" + ($errPct|tostring) + "%</div><div class=\"pf-kpi-sub\">failed: " + ($errCnt|tostring) + " reqs</div></div>"
+   "<div class=\"pf-kpi\"><div class=\"pf-kpi-label\">Checks Pass</div><div class=\"pf-kpi-value " + $chkCls + "\">" + ($chkPct|tostring) + "%</div><div class=\"pf-kpi-sub\">k6 assertions</div></div>"
+   "<div class=\"pf-kpi\"><div class=\"pf-kpi-label\">Latency P95</div><div class=\"pf-kpi-value " + $latCls + "\">" + ($p95|tostring) + " <span style=\"font-size:12px;font-weight:400\">ms</span></div><div class=\"pf-kpi-sub\">P50 " + ($p50|tostring) + " ms &middot; max " + ($p99|tostring) + " ms</div></div>"
+ "</div>"
+ "<div class=\"pf-tables\">"
+   "<div><div class=\"pf-section-title\">Проверки (Checks)</div><table class=\"pf-table\"><thead><tr><th>Проверка</th><th>Pass %</th><th>OK</th><th>Fail</th></tr></thead><tbody>" + $checksRows + "</tbody></table></div>"
+   "<div><div class=\"pf-section-title\">SLO Пороги (Thresholds)</div><table class=\"pf-table\"><thead><tr><th>Метрика</th><th>Порог</th><th>Статус</th></tr></thead><tbody>" + $thrRows + "</tbody></table></div>"
+ "</div>"
+ "<div style=\"margin-top:12px\"><div class=\"pf-section-title\">Задержки по маршрутам и сценариям (ms)</div><table class=\"pf-table\"><thead><tr><th>Метрика / Сценарий</th><th>Avg</th><th>P50</th><th>P95</th><th>Max</th></tr></thead><tbody>" + $latRows + "</tbody></table></div>"
+ "</div>"

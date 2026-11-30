#!/usr/bin/env python3
"""Small deterministic exercises for the ProductsFlow study site.

The exercises model individual mechanisms. They use no services, dependencies,
network access, credentials or project configuration.
"""

import argparse
from collections import OrderedDict
from math import ceil


def struct_copy(compare):
    calls, size = 100_000, 256
    copies = 0 if compare else calls
    return f"calls={calls}, copies={copies}, payload_copied_bytes={copies * size}"


def await_paths(compare):
    requests, workers, io_ms = 20, 4, 100
    waves = 1 if compare else ceil(requests / workers)
    occupied = 0 if compare else workers
    return f"io_waves={waves}, makespan_ms={waves * io_ms}, workers_waiting={occupied}"


def cas_generation(compare):
    snapshot = ("A", 0)
    current = ("A", 2)  # Another actor wrote B, then A again.
    matches = snapshot == current if compare else snapshot[0] == current[0]
    return f"saved_generation={snapshot[1]}, current_generation={current[1]}, stale_cas_accepted={matches}"


def enumeration(compare):
    evaluated = 0

    def matching():
        nonlocal evaluated
        for value in range(1, 7):
            evaluated += 1
            if value % 2 == 0:
                yield value

    if compare:
        values = list(matching())
        count, first = len(values), values[0]
    else:
        count, first = sum(1 for _ in matching()), next(matching())

    return f"count={count}, first={first}, predicate_calls={evaluated}"


def deadline_budget(durations, budget, propagate):
    elapsed = 0
    completed = 0
    for duration in durations:
        remaining = max(0, budget - elapsed) if propagate else budget
        elapsed += min(remaining, duration)
        if duration > remaining:
            break
        completed += 1
    return elapsed, completed


def request_scope(compare):
    elapsed, steps = deadline_budget([45, 70], 100, compare)
    return f"elapsed_ms={elapsed}, steps_completed={steps}, within_request_budget={elapsed <= 100}"


def latency_diagnosis(compare):
    cpu_ms = 10 if compare else 80
    dependency_ms = 80 if compare else 10
    queue_ms = 10
    samples = [cpu_ms + dependency_ms + queue_ms for _ in range(100)]
    p99 = sorted(samples)[ceil(len(samples) * 0.99) - 1]
    return f"p99_ms={p99}, cpu_ms={cpu_ms}, dependency_ms={dependency_ms}, queue_ms={queue_ms}"


def cpu_quota(compare):
    work_ms, period_ms = 120, 100
    quota_ms = 100 if compare else 50
    periods_waited = (work_ms - 1) // quota_ms
    throttled = periods_waited * (period_ms - quota_ms)
    return f"cpu_work_ms={work_ms}, throttled_ms={throttled}, elapsed_ms={work_ms + throttled}"


def plan_visibility(compare):
    visible = [True] * 6 + [compare] * 4
    matches = range(len(visible))
    heap_fetches = sum(not visible[row] for row in matches)
    return f"index_matches={len(visible)}, all_visible_pages={sum(visible)}, heap_fetches={heap_fetches}"


def snapshots(compare):
    committed, pending = 8, 12
    reader_value = committed if compare else pending
    return f"read_waits_for_writer={not compare}, read_value={reader_value}, second_writer_waits=True"


def mongo_projection(compare):
    events = [(7, "old"), (9, "current"), (8, "late"), (9, "current")]
    version, document = 0, ""
    history = []
    for incoming, payload in events:
        if not compare or incoming > version:
            version, document = incoming, payload
            history.append(version)
    return f"version={version}, document={document}, writes={len(history)}, history={history}"


def redis_burst(compare):
    groups = [range(4) for _ in range(3)]
    independent_loads = sum(len(group) for group in groups)
    loads = int(any(groups)) if compare else independent_loads
    return f"clients={independent_loads}, groups={len(groups)}, origin_loads={loads}"


def search_freshness(compare):
    desired_ttl_s, url_remaining_s, safety_margin_s = 90, 40, 5
    effective = min(desired_ttl_s, url_remaining_s - safety_margin_s) if compare else desired_ttl_s
    return f"response_ttl_s={effective}, url_remaining_s={url_remaining_s}, expiry_gap_s={url_remaining_s - effective}"


def category_shard(compare):
    # The receiving shard applied the insert before the source applied its delete.
    snapshot_ms = 18 if compare else 6
    rows = [("featured", snapshot_ms < 15), ("other", snapshot_ms >= 5)]
    count = sum(present for _, present in rows)
    return f"snapshot_ms={snapshot_ms}, copies_in_combined_read={count}, shards_if_filter_clothing=1"


def bulkhead(compare):
    pool, api_demand, worker_demand = 32, 16, 26
    worker_budget = 16 if compare else pool
    workers = min(worker_demand, worker_budget)
    available = pool - workers
    return f"worker_connections={workers}, api_admitted={min(available, api_demand)}, api_queued={max(0, api_demand - available)}"


def retry_contract(compare):
    stored = set()
    effects = 0
    for key in ("payment-13", "payment-13"):
        if not compare or key not in stored:
            effects += 1
            stored.add(key)
    return f"attempts=2, unique_keys={len(stored)}, business_effects={effects}"


def aggregate_version(compare):
    version = 11
    accepted = 0
    for expected in (11, 11):
        if not compare or expected == version:
            accepted += 1
            version += 1
    return f"accepted={accepted}, conflicts={2 - accepted}, final_version={version}"


def replica_freshness(compare):
    required, replica, primary = 41, 40, 41
    chosen = primary if compare and replica < required else replica
    return f"required={required}, read_version={chosen}, read_your_writes={chosen >= required}"


def inbox_dedup(compare):
    deliveries = ("evt-1", "evt-1", "evt-1")
    inbox = set()
    effects = 0
    for event in deliveries:
        if not compare or event not in inbox:
            effects += 1
            inbox.add(event)
    return f"deliveries={len(deliveries)}, inbox_keys={len(inbox)}, effects={effects}"


def offset_recovery(compare):
    offset = 7
    committed_before_crash = offset if compare else offset + 1
    replay = committed_before_crash == offset
    effected = {offset} if replay else set()
    return f"next_offset_after_crash={committed_before_crash}, replayed={replay}, effects={len(effected)}"


def rabbit_route(compare):
    has_binding, broker_confirmed = False, True
    mandatory = compare
    returned = mandatory and not has_binding
    return f"broker_confirmed={broker_confirmed}, queue_copies={int(has_binding)}, returned={returned}"


def saga_timeout(compare):
    state = "reserved"
    compensations = 0
    for message in ("capture", "timeout", "timeout"):
        if message == "capture":
            state = "completed"
        elif not compare or state == "reserved":
            state = "cancelled"
            compensations += 1
    return f"state={state}, compensation_commands={compensations}"


def payment_unknown(compare):
    psp_state, customer_result = "captured", "timeout"
    action = "reconcile" if compare and customer_result == "timeout" else "release"
    reservation = "kept" if action == "reconcile" and psp_state == "captured" else "released"
    return f"action={action}, psp_state={psp_state}, reservation={reservation}"


def grpc_deadline(compare):
    elapsed, steps = deadline_budget([30, 55, 40], 100, compare)
    return f"original_budget_ms=100, elapsed_ms={elapsed}, completed_rpcs={steps}"


def wire_semantics(compare):
    wire = {"amount": 300}
    cents = wire["amount"] if compare else wire["amount"] * 100
    return f"decode_ok=True, interpreted_minor_units={cents}, correct_amount={cents == 300}"


def jwt_audience(compare):
    claims = {"issuer": "test-realm", "audience": "catalog", "expiry_s": 60}
    signature_ok = True  # Fixture: verification already completed upstream.
    accepted = signature_ok and (
        not compare or (claims["audience"] == "orders" and claims["expiry_s"] > 0)
    )
    return f"signature_ok={signature_ok}, intended_api=orders, claimed_audience={claims['audience']}, accepted={accepted}"


def csrf_boundary(compare):
    cookie_valid = True
    expected, supplied = "fixture-value", ""
    accepted = cookie_valid and (not compare or expected == supplied)
    return f"cookie_valid={cookie_valid}, csrf_present={bool(supplied)}, mutation_allowed={accepted}"


def retry_amplification(compare):
    attempts = [1, 1, 2] if compare else [3, 3, 3]
    dependency_calls = 1
    for layer_attempts in attempts:
        dependency_calls *= layer_attempts
    return f"layer_attempts={attempts}, max_dependency_calls={dependency_calls}"


def vacuum_horizon(compare):
    old_versions = [(row, 15) for row in range(3000)]
    oldest_snapshot = 20 if compare else 10
    retained = sum(oldest_snapshot <= version_expires for _, version_expires in old_versions)
    return f"oldest_snapshot={oldest_snapshot}, reclaimed={len(old_versions) - retained}, dead_remaining={retained}"


def load_gate(compare):
    planned = 20_000
    sent, failures = (19950, 79) if compare else (19600, 490)
    starts_ratio = sent / planned
    error_ratio = failures / sent
    passed = 0.99 <= starts_ratio <= 1.01 and error_ratio < 0.005
    return f"sent={sent}, successful={sent-failures}, plan_pct={100*starts_ratio:.2f}, error_pct={100*error_ratio:.2f}, pass={passed}"


def burn_rate(compare):
    requests, budget_pct = 100_000, 0.1
    errors = 90 if compare else 500
    error_pct = 100 * errors / requests
    return f"error_pct={error_pct:.2f}, budget_pct={budget_pct:.1f}, burn={error_pct / budget_pct:.1f}x"


def rollout_drain(compare):
    duration_s = 8
    grace_s = 12 if compare else 5
    new_traffic_admitted = False  # Readiness is already false in both cases.
    return f"new_traffic_admitted={new_traffic_admitted}, grace_s={grace_s}, in_flight_completed={duration_s <= grace_s}"


def isolated_fixtures(compare):
    stored = set()
    inserted = []
    for run in range(2):
        key = (run if compare else 0, "cart-1")
        inserted.append(key not in stored)
        stored.add(key)
    return f"run1_inserted={inserted[0]}, run2_inserted={inserted[1]}, rows={len(stored)}"


def claim_review(compare):
    evidence = {"broker_ack": True, "database_effects": 2}
    valid = evidence["database_effects"] == 1 if compare else evidence["broker_ack"]
    return f"broker_ack={evidence['broker_ack']}, effects={evidence['database_effects']}, claim_accepted={valid}"


def capacity_estimate(compare):
    total_rps, average_latency_s = 5000, 0.12
    checkout_rate = 200 if compare else 100
    dependency_rate = checkout_rate * 5
    return f"mean_in_flight={total_rps * average_latency_s:.0f}, checkout_per_s={checkout_rate}, downstream_calls_per_s={dependency_rate}"


def cache_sensitivity(compare):
    requests = 10000
    hits = 9700 if compare else 9900
    missed = requests - hits
    return f"hit_rate_pct={100 * hits / requests:.1f}, origin_rps={missed}, origin_ratio_vs_99pct={missed / 100:.1f}x"


def lost_update(compare):
    balance = 0
    if compare:
        for _ in range(2):
            balance += 1  # Serialised read-modify-write in the model.
    else:
        first_read = second_read = balance
        balance = first_read + 1
        balance = second_read + 1
    return f"attempted_increments=2, final_value={balance}, invariant={balance == 2}"


def keyset_ties(compare):
    rows = sorted([(1, 4), (1, 5), (1, 6), (2, 7)])
    cursor = rows[0]
    page = [row for row in rows if (row > cursor if compare else row[0] > cursor[0])]
    return f"cursor={cursor}, next_ids={[row[1] for row in page]}, missing_ties={3-len(page)}"


def lru_replay(compare):
    capacity = 3 if compare else 2
    cache = OrderedDict()
    hits = 0
    access = "ABCABC"
    for key in access:
        if key in cache:
            hits += 1
            cache.move_to_end(key)
        else:
            cache[key] = True
            if len(cache) > capacity:
                cache.popitem(last=False)
    return f"capacity={capacity}, hits={hits}, misses={len(access)-hits}, keys={list(cache)}"


def rollout_decision(compare):
    age_s = 40 if compare else 20
    freshness_budget_s = 30
    decision = "rollback" if age_s > freshness_budget_s else "continue"
    return f"p99_ms=140, freshness_s={age_s}, budget_s={freshness_budget_s}, decision={decision}"


def cheatsheet_formulas(compare):
    requests_s = 1600 if compare else 800
    duration_s, errors_pct, allowed_pct = 0.125, 0.4, 0.1
    queue, drain_margin_s = 24000, 200
    return f"in_flight={requests_s * duration_s:.0f}, burn={errors_pct / allowed_pct:.0f}x, drain_seconds={queue // drain_margin_s}"


def response_rubric(compare):
    criteria = [2, 2, 1, 2] if compare else [2, 1, 0, 1]
    labels = ("guarantee", "causal_chain", "measurement", "limits")
    lowest = labels[criteria.index(min(criteria))]
    return f"points={sum(criteria)}/8, first_revision={lowest}"


def freshness_terms(compare):
    accepted_ms, received_ms, visible_ms = 0, 40, 140
    interval = visible_ms - accepted_ms if compare else received_ms - accepted_ms
    dimension = "end_to_end_freshness_ms" if compare else "delivery_elapsed_ms"
    return f"{dimension}={interval}, projection_to_visibility_ms={visible_ms-received_ms}"


def repeating_experiment(compare):
    warm_hits, cold_hits = 90, 40
    hits, requests = (warm_hits + cold_hits, 200) if compare else (warm_hits, 100)
    result = f"requests={requests}, hits={hits}, hit_pct={100*hits/requests:.0f}, warm_pct={warm_hits}"
    return f"{result}, cold_pct={cold_hits}" if compare else result


EXERCISES = {
    "csharp-fundamentals": struct_copy,
    "dotnet-runtime-async": await_paths,
    "concurrency-multithreading-dotnet": cas_generation,
    "csharp-linq-collections-generics": enumeration,
    "aspnet-di-middleware": request_scope,
    "profiling-diagnostics": latency_diagnosis,
    "linux-os-internals": cpu_quota,
    "databases-sql": plan_visibility,
    "mssql-deep-dive": snapshots,
    "mongodb-deep-dive": mongo_projection,
    "redis-deep-dive": redis_burst,
    "nosql-search-storage": search_freshness,
    "database-sharding": category_shard,
    "architecture": bulkhead,
    "patterns-solid": retry_contract,
    "ddd-cqrs-es": aggregate_version,
    "distributed-systems-ddia": replica_freshness,
    "messaging-sagas": inbox_dedup,
    "kafka-deep-dive": offset_recovery,
    "rabbitmq-deep-dive": rabbit_route,
    "masstransit-deep-dive": saga_timeout,
    "saga-visualizer": payment_unknown,
    "networking-protocols-grpc": grpc_deadline,
    "api-design-contracts": wire_semantics,
    "security-auth-cryptography": jwt_audience,
    "storefront-auth": csrf_boundary,
    "highload-p0-p4": retry_amplification,
    "storage-resilience": vacuum_horizon,
    "k6-load-testing": load_gate,
    "observability-devops": burn_rate,
    "cicd-k8s-gitops": rollout_drain,
    "testing-practice": isolated_fixtures,
    "interview-qa": claim_review,
    "interview-system-design": capacity_estimate,
    "sd-calculator": cache_sensitivity,
    "interview-livecoding": lost_update,
    "livecoding-sql-csharp": keyset_ties,
    "algorithms-backend-csharp": lru_replay,
    "interview-behavioral-leadership": rollout_decision,
    "interview-cheatsheet": cheatsheet_formulas,
    "interview-simulator": response_rubric,
    "glossary": freshness_terms,
    "study-plan-14days": repeating_experiment,
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("topic", nargs="?", choices=tuple(EXERCISES))
    parser.add_argument("variant", nargs="?", choices=("baseline", "compare"), default="baseline")
    parser.add_argument("--list", action="store_true", help="list the exercise IDs")
    args = parser.parse_args()
    if args.list:
        print("\n".join(EXERCISES))
    elif args.topic is None:
        parser.error("provide a topic or --list")
    else:
        print(EXERCISES[args.topic](args.variant == "compare"))


if __name__ == "__main__":
    main()

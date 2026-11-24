import { useEffect, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  DndContext,
  KeyboardSensor,
  PointerSensor,
  useDraggable,
  useDroppable,
  useSensor,
  useSensors,
} from "@dnd-kit/core";
import { Alert, Button } from "@mui/material";
import {
  api,
  ApiError,
  canMove,
  statuses,
  type Actor,
  type Ticket,
  type TicketStatus,
} from "./api";
import type { Copy } from "./locale";
import { TicketConversation } from "./TicketConversation";

export function Board({ actor, copy }: { actor: Actor; copy: Copy }) {
  const client = useQueryClient();
  const [conversation, setConversation] = useState<string>();
  const queryKey = ["board", actor.id];
  const board = useQuery({
    queryKey,
    queryFn: () => api<Ticket[]>("/board"),
    refetchInterval: 30_000,
  });
  const patch = useMutation({
    mutationFn: ({
      ticket,
      status,
    }: {
      ticket: Ticket;
      status: TicketStatus;
    }) =>
      api<Ticket>("/tickets/" + ticket.id + "/status", {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ status, expectedVersion: ticket.version }),
      }),
    onSettled: () => client.invalidateQueries({ queryKey }),
  });
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 8 } }),
    useSensor(KeyboardSensor),
  );

  useEffect(() => {
    if (!actor.isOperator) return;
    let stop = false;
    let socket: WebSocket | undefined;
    let timer: number | undefined;
    let backoff = 1_000;

    function connect() {
      const url = new URL("/api/v1/support/ws", window.location.href);
      url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
      socket = new WebSocket(url);
      socket.onopen = () => {
        backoff = 1_000;
        void client.invalidateQueries({ queryKey: ["board", actor.id] });
      };
      socket.onmessage = (message) => {
        if (message.data === '{"type":"board.changed"}')
          void client.invalidateQueries({ queryKey: ["board", actor.id] });
      };
      socket.onclose = (event) => {
        if (event.code === 1008) {
          void client.invalidateQueries({ queryKey: ["session"] });
        } else if (!stop) {
          timer = window.setTimeout(connect, backoff);
          backoff = Math.min(backoff * 2, 30_000);
        }
      };
    }

    connect();
    return () => {
      stop = true;
      window.clearTimeout(timer);
      socket?.close();
    };
  }, [actor.id, actor.isOperator, client]);

  function move(ticket: Ticket, target: TicketStatus) {
    if (actor.isOperator && !patch.isPending && canMove(ticket.status, target))
      patch.mutate({ ticket, status: target });
  }

  if (board.isPending) return <p>{copy.loading}</p>;
  if (board.isError) return <Alert severity="error">{copy.error}</Alert>;

  return (
    <>
      {patch.isError && (
        <Alert severity="warning">
          {patch.error instanceof ApiError && patch.error.status === 409
            ? copy.conflict
            : copy.error}
        </Alert>
      )}
      <DndContext
        sensors={sensors}
        onDragEnd={({ active, over }) => {
          const ticket = board.data.find((item) => item.id === active.id);
          const target = statuses.find((status) => status === over?.id);
          if (ticket && target) move(ticket, target);
        }}
      >
        <div className="board">
          {statuses.map((status) => (
            <Column
              key={status}
              status={status}
              copy={copy}
              tickets={board.data.filter((ticket) => ticket.status === status)}
              operator={actor.isOperator}
              move={move}
              open={setConversation}
              busy={patch.isPending}
            />
          ))}
        </div>
      </DndContext>
      {conversation && (
        <TicketConversation
          key={conversation}
          id={conversation}
          actor={actor}
          copy={copy}
          close={() => setConversation(undefined)}
        />
      )}
    </>
  );
}

function Column({
  status,
  copy,
  tickets,
  operator,
  move,
  open,
  busy,
}: {
  status: TicketStatus;
  copy: Copy;
  tickets: Ticket[];
  operator: boolean;
  move: (ticket: Ticket, target: TicketStatus) => void;
  open: (id: string) => void;
  busy: boolean;
}) {
  const { setNodeRef, isOver } = useDroppable({
    id: status,
    disabled: !operator,
  });
  return (
    <section
      ref={setNodeRef}
      className={"column" + (isOver ? " column-over" : "")}
      aria-label={copy.status[status]}
    >
      <header>
        <h2>{copy.status[status]}</h2>
        <span>{tickets.length}</span>
      </header>
      {tickets.length === 0 && <p className="empty">{copy.empty}</p>}
      {tickets.map((ticket) => (
        <Card
          key={ticket.id}
          ticket={ticket}
          copy={copy}
          operator={operator}
          move={move}
          open={open}
          busy={busy}
        />
      ))}
    </section>
  );
}

function Card({
  ticket,
  copy,
  operator,
  move,
  open,
  busy,
}: {
  ticket: Ticket;
  copy: Copy;
  operator: boolean;
  move: (ticket: Ticket, target: TicketStatus) => void;
  open: (id: string) => void;
  busy: boolean;
}) {
  const next = statuses[statuses.indexOf(ticket.status) + 1];
  const drag = useDraggable({
    id: ticket.id,
    disabled: !operator || !next || busy,
  });
  return (
    <article
      ref={drag.setNodeRef}
      className="ticket"
      style={
        drag.transform
          ? {
              transform:
                "translate(" +
                drag.transform.x +
                "px," +
                drag.transform.y +
                "px)",
              zIndex: 3,
            }
          : {}
      }
    >
      <div
        className={operator && next ? "handle" : ""}
        {...(operator && next
          ? {
              ...drag.attributes,
              ...drag.listeners,
              ref: drag.setActivatorNodeRef,
            }
          : {})}
      >
        <time dateTime={ticket.createdAt}>
          {new Intl.DateTimeFormat(document.documentElement.lang, {
            dateStyle: "medium",
          }).format(new Date(ticket.createdAt))}
        </time>
        <h3>{ticket.subject}</h3>
      </div>
      <p>{ticket.body}</p>
      <Button size="small" onClick={() => open(ticket.id)}>
        {copy.thread}
      </Button>
      {operator && next && (
        <Button
          onClick={() => move(ticket, next)}
          disabled={busy}
          size="small"
          aria-label={copy.move + ": " + copy.status[next]}
        >
          {copy.status[next]} →
        </Button>
      )}
    </article>
  );
}

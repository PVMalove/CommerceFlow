import { useRef, useState, type FormEvent } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, Button, TextField } from "@mui/material";
import { api, type Intake as IntakeStatus } from "./api";
import type { Copy } from "./locale";

export function Intake({ copy }: { copy: Copy }) {
  const [subject, subjectChanged] = useState("");
  const [body, bodyChanged] = useState("");
  const [voice, voiceChanged] = useState<File | undefined>();
  const [accepted, setAccepted] = useState<IntakeStatus | undefined>();
  const request = useRef<string | undefined>(undefined);
  const client = useQueryClient();
  const send = useMutation({
    mutationFn: () => {
      request.current ??= crypto.randomUUID();
      const headers = { "Idempotency-Key": request.current };
      return voice
        ? api<IntakeStatus>("/intakes/voice", {
            method: "POST",
            body: voice,
            headers: {
              ...headers,
              "X-Support-Subject": encodeURIComponent(subject),
            },
          })
        : api<IntakeStatus>("/intakes/text", {
            method: "POST",
            body: JSON.stringify({ subject, body }),
            headers: { ...headers, "Content-Type": "application/json" },
          });
    },
    onSuccess: (intake) => {
      setAccepted(intake);
      request.current = undefined;
      subjectChanged("");
      bodyChanged("");
      voiceChanged(undefined);
      void client.invalidateQueries({ queryKey: ["board"] });
    },
  });
  const progress = useQuery({
    queryKey: ["intake", accepted?.id],
    enabled: accepted !== undefined,
    initialData: accepted,
    queryFn: () => api<IntakeStatus>("/intakes/" + accepted?.id),
    refetchInterval: (query) =>
      ["created", "failed"].includes(query.state.data?.status ?? "")
        ? false
        : 2_000,
  });

  function submit(event: FormEvent) {
    event.preventDefault();
    send.mutate();
  }

  return (
    <form className="intake-form" onSubmit={submit}>
      <TextField
        label={copy.subject}
        required
        value={subject}
        disabled={send.isPending}
        slotProps={{ htmlInput: { maxLength: 200 } }}
        onChange={(event) => {
          request.current = undefined;
          subjectChanged(event.target.value);
        }}
      />
      {!voice && (
        <TextField
          label={copy.message}
          required
          multiline
          minRows={5}
          value={body}
          disabled={send.isPending}
          slotProps={{ htmlInput: { maxLength: 10_000 } }}
          onChange={(event) => {
            request.current = undefined;
            bodyChanged(event.target.value);
          }}
        />
      )}
      <div className="audio">
        {voice ? (
          <>
            <span>{voice.name}</span>
            <Button
              disabled={send.isPending}
              onClick={() => {
                request.current = undefined;
                voiceChanged(undefined);
              }}
            >
              {copy.remove}
            </Button>
          </>
        ) : (
          <Button
            component="label"
            variant="outlined"
            disabled={send.isPending}
          >
            {copy.attach}
            <input
              hidden
              type="file"
              accept="audio/*,.oga,.ogg,.webm"
              onChange={(event) => {
                request.current = undefined;
                voiceChanged(event.target.files?.[0]);
              }}
            />
          </Button>
        )}
      </div>
      <Button
        type="submit"
        variant="contained"
        disabled={send.isPending || !subject.trim() || (!voice && !body.trim())}
      >
        {copy.submit}
      </Button>
      {send.isError && <Alert severity="error">{copy.error}</Alert>}
      {progress.data && (
        <Alert severity={progress.data.status === "failed" ? "error" : "info"}>
          {copy.intake[progress.data.status]}
        </Alert>
      )}
    </form>
  );
}

export function Telegram({ copy }: { copy: Copy }) {
  const code = useMutation({
    mutationFn: () =>
      api<{ code: string }>("/telegram/grants", { method: "POST" }),
  });
  return (
    <section className="intake-form">
      <p>{copy.codeHint}</p>
      <Button
        variant="contained"
        disabled={code.isPending}
        onClick={() => code.mutate()}
      >
        {copy.code}
      </Button>
      {code.data && <output>/link {code.data.code}</output>}
      {code.isError && <Alert severity="error">{copy.error}</Alert>}
    </section>
  );
}

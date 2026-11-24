import { lazy, StrictMode, Suspense, useState, type FormEvent } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter, NavLink, Route, Routes } from "react-router";
import {
  QueryClient,
  QueryClientProvider,
  useMutation,
  useQuery,
} from "@tanstack/react-query";
import {
  Alert,
  Button,
  CssBaseline,
  TextField,
  ThemeProvider,
  createTheme,
} from "@mui/material";
import { api, ApiError, type Actor } from "./api";
import { language, type Copy, type Locale } from "./locale";
import "./styles.css";

const Board = lazy(() =>
  import("./Board").then(({ Board }) => ({ default: Board })),
);
const Intake = lazy(() =>
  import("./Intake").then(({ Intake }) => ({ default: Intake })),
);
const Telegram = lazy(() =>
  import("./Intake").then(({ Telegram }) => ({ default: Telegram })),
);

const History = lazy(() =>
  import("./TicketConversation").then(({ History }) => ({ default: History })),
);

const client = new QueryClient({
  defaultOptions: { queries: { retry: false } },
});
const theme = createTheme({
  palette: {
    primary: { main: "#22574d" },
    background: { default: "#f7f8f4" },
    text: { primary: "#1c3029" },
  },
  shape: { borderRadius: 9 },
  typography: {
    fontFamily: "system-ui, sans-serif",
    button: { textTransform: "none", fontWeight: 650 },
  },
});

function App() {
  const [locale, setLocale] = useState<Locale>(
    localStorage.getItem("support-language") === "hy" ? "hy" : "ru",
  );
  const copy = language[locale];
  document.documentElement.lang = locale;
  const session = useQuery({
    queryKey: ["session"],
    queryFn: () => api<Actor>("/session"),
    refetchInterval: 30_000,
  });
  const logout = useMutation({
    mutationFn: () => api<void>("/session", { method: "DELETE" }),
    onSuccess: () => {
      client.removeQueries({ queryKey: ["board"] });
      client.removeQueries({ queryKey: ["intake"] });
      client.removeQueries({ queryKey: ["history"] });
      client.removeQueries({ queryKey: ["conversation"] });
      void client.invalidateQueries({ queryKey: ["session"] });
    },
  });

  const actor = session.isSuccess ? session.data : undefined;
  return (
    <>
      <header className="top">
        <div className="brand">
          Products<span>Flow</span>
        </div>
        <div className="top-actions">
          <select
            aria-label="Русский / Հայերեն"
            value={locale}
            onChange={(event) => {
              const value = event.target.value as Locale;
              localStorage.setItem("support-language", value);
              setLocale(value);
            }}
          >
            <option value="ru">Русский</option>
            <option value="hy">Հայերեն</option>
          </select>
          {actor && (
            <Button onClick={() => logout.mutate()}>{copy.logout}</Button>
          )}
        </div>
      </header>
      <main>
        <h1>{copy.title}</h1>
        {session.isPending ? (
          <p>{copy.loading}</p>
        ) : actor ? (
          <>
            <nav>
              <NavLink to="/" end>
                {copy.board}
              </NavLink>
              <NavLink to="/history">{copy.history}</NavLink>
              <NavLink to="/new">{copy.newTicket}</NavLink>
              <NavLink to="/telegram">{copy.telegram}</NavLink>
            </nav>
            <Suspense fallback={<p>{copy.loading}</p>}>
              <Routes>
                <Route path="/new" element={<Intake copy={copy} />} />
                <Route
                  path="/history"
                  element={<History actor={actor} copy={copy} />}
                />
                <Route path="/telegram" element={<Telegram copy={copy} />} />
                <Route path="*" element={<Board actor={actor} copy={copy} />} />
              </Routes>
            </Suspense>
          </>
        ) : (
          <SignIn
            copy={copy}
            failed={
              session.error instanceof ApiError && session.error.status !== 401
            }
          />
        )}
      </main>
    </>
  );
}

function SignIn({ copy, failed }: { copy: Copy; failed: boolean }) {
  const [token, setToken] = useState("");
  const signin = useMutation({
    mutationFn: () =>
      api<void>("/session", {
        method: "POST",
        headers: { Authorization: "Bearer " + token.trim() },
      }),
    onSuccess: () => {
      setToken("");
      void client.invalidateQueries({ queryKey: ["session"] });
    },
  });
  function submit(event: FormEvent) {
    event.preventDefault();
    signin.mutate();
  }
  return (
    <form className="intake-form" onSubmit={submit}>
      <TextField
        value={token}
        label={copy.token}
        type="password"
        autoComplete="off"
        required
        onChange={(event) => setToken(event.target.value)}
      />
      <Button type="submit" variant="contained" disabled={signin.isPending}>
        {copy.signin}
      </Button>
      {(failed || signin.isError) && (
        <Alert severity="error">{copy.error}</Alert>
      )}
    </form>
  );
}

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <ThemeProvider theme={theme}>
      <CssBaseline />
      <QueryClientProvider client={client}>
        <BrowserRouter>
          <App />
        </BrowserRouter>
      </QueryClientProvider>
    </ThemeProvider>
  </StrictMode>,
);

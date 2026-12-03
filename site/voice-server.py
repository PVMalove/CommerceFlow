#!/usr/bin/env python3
"""
Локальный сервер нейросетевой озвучки для статического сайта ProductsFlow.
Поддерживает два бесплатных движка (0 токенов LLM, без API-ключей):
  1. Microsoft Edge Neural TTS (Светлана / Дмитрий) — студийные онлайн-голоса.
  2. Piper TTS (Ирина / Дмитрий) — 100% локальная офлайн-нейросеть ONNX на CPU (~0.17 сек на фразу).

При пропадании интернета Edge-голоса автоматически переключаются на локальный офлайн Piper!

Запуск:
    python3 site/voice-server.py
"""

import asyncio
import hashlib
import io
import json
import os
import subprocess
import sys
import threading
import wave
from collections import OrderedDict
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlparse

# Подхватываем локальное venv рядом со скриптом (lib и lib64 для Linux/Fedora)
SITE_DIR = Path(__file__).resolve().parent
for lib_dir in ("lib", "lib64"):
    for sp in (SITE_DIR / ".venv-tts" / lib_dir).glob("python*/site-packages"):
        if str(sp) not in sys.path:
            sys.path.insert(0, str(sp))

try:
    import edge_tts
except ImportError:
    edge_tts = None

HOST = os.environ.get("TTS_HOST", "127.0.0.1")
PORT = int(os.environ.get("TTS_PORT", "8765"))

PIPER_BIN = SITE_DIR / ".venv-tts" / "piper" / "piper" / "piper"
PIPER_MODELS = SITE_DIR / ".venv-tts" / "piper" / "models"

EDGE_VOICES = {
    "svetlana": ("ru-RU-SvetlanaNeural", "Светлана (Edge Neural ★)"),
    "dmitry": ("ru-RU-DmitryNeural", "Дмитрий (Edge Neural ★)"),
}

PIPER_VOICES = {
    "piper_irina": (PIPER_MODELS / "ru_RU-irina-medium.onnx", "Ирина (Офлайн CPU ★)"),
    "piper_dmitri": (PIPER_MODELS / "ru_RU-dmitri-medium.onnx", "Дмитрий (Офлайн CPU ★)"),
}

# LRU-кэш готовых аудио-фрагментов в памяти: cache_key -> (content_type, bytes)
CACHE_MAX = 250
CACHE_LOCK = threading.Lock()
AUDIO_CACHE: OrderedDict[str, tuple[str, bytes]] = OrderedDict()


def available_voices() -> list[dict]:
    out = []
    if edge_tts is not None:
        for vid, (_, label) in EDGE_VOICES.items():
            out.append({"id": vid, "label": label, "engine": "edge-tts"})
    if PIPER_BIN.is_file():
        for vid, (model_path, label) in PIPER_VOICES.items():
            if model_path.is_file():
                out.append({"id": vid, "label": label, "engine": "piper-offline"})
    return out


def rate_to_edge(rate_float: float) -> str:
    rate_float = max(0.7, min(1.6, rate_float))
    pct = int(round((rate_float - 1.0) * 100))
    return f"+{pct}%" if pct >= 0 else f"{pct}%"


async def synthesize_edge_mp3(text: str, voice_key: str, rate_float: float) -> bytes:
    if edge_tts is None:
        raise RuntimeError("edge-tts is not installed")
    voice_id = EDGE_VOICES.get(voice_key, EDGE_VOICES["svetlana"])[0]
    rate_str = rate_to_edge(rate_float)
    communicate = edge_tts.Communicate(text, voice_id, rate=rate_str)
    chunks = []
    async for chunk in communicate.stream():
        if chunk["type"] == "audio":
            chunks.append(chunk["data"])
    audio = b"".join(chunks)
    if not audio:
        raise RuntimeError("Empty audio from edge-tts")
    return audio


def synthesize_piper_wav(text: str, voice_key: str, rate_float: float) -> bytes:
    model_path = PIPER_VOICES.get(voice_key, PIPER_VOICES["piper_irina"])[0]
    if not PIPER_BIN.is_file() or not model_path.is_file():
        raise RuntimeError(f"Piper binary or model missing: {model_path}")

    sample_rate = 22050
    cfg_path = Path(str(model_path) + ".json")
    if cfg_path.is_file():
        try:
            cfg = json.loads(cfg_path.read_text(encoding="utf-8"))
            sample_rate = int(cfg.get("audio", {}).get("sample_rate", 22050))
        except Exception:
            pass

    # В Piper length_scale обратно пропорционален скорости (больше rate = меньше length_scale)
    rate_clamped = max(0.7, min(1.6, rate_float))
    length_scale = f"{1.0 / rate_clamped:.3f}"

    proc = subprocess.run(
        [
            str(PIPER_BIN),
            "--model",
            str(model_path),
            "--length_scale",
            length_scale,
            "--sentence_silence",
            "0.25",
            "--output-raw",
        ],
        input=(text + "\n").encode("utf-8"),
        capture_output=True,
        timeout=20,
        check=True,
    )
    pcm = proc.stdout
    if not pcm:
        raise RuntimeError("Empty PCM output from Piper")

    buf = io.BytesIO()
    with wave.open(buf, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)  # 16-bit PCM
        wf.setframerate(sample_rate)
        wf.writeframes(pcm)
    return buf.getvalue()


def synthesize_audio(text: str, voice_key: str, rate_float: float) -> tuple[str, bytes]:
    cache_key = hashlib.sha256(f"{voice_key}|{rate_float:.2f}|{text}".encode("utf-8")).hexdigest()
    with CACHE_LOCK:
        if cache_key in AUDIO_CACHE:
            AUDIO_CACHE.move_to_end(cache_key)
            return AUDIO_CACHE[cache_key]

    if voice_key in PIPER_VOICES:
        result = ("audio/wav", synthesize_piper_wav(text, voice_key, rate_float))
    else:
        try:
            result = ("audio/mpeg", asyncio.run(synthesize_edge_mp3(text, voice_key, rate_float)))
        except Exception:
            # Автоматический офлайн-фоллбэк на локальный Piper, если нет сети / Edge недоступен
            fallback_key = "piper_dmitri" if voice_key == "dmitry" else "piper_irina"
            result = ("audio/wav", synthesize_piper_wav(text, fallback_key, rate_float))

    with CACHE_LOCK:
        AUDIO_CACHE[cache_key] = result
        while len(AUDIO_CACHE) > CACHE_MAX:
            AUDIO_CACHE.popitem(last=False)
    return result


class VoiceSiteHandler(SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=str(SITE_DIR), **kwargs)

    def log_message(self, format, *args):
        pass

    def send_cors_headers(self):
        self.send_header("Access-Control-Allow-Origin", "*")
        self.send_header("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
        self.send_header("Access-Control-Allow-Headers", "Content-Type")

    def do_OPTIONS(self):
        self.send_response(204)
        self.send_cors_headers()
        self.end_headers()

    def do_GET(self):
        parsed = urlparse(self.path)
        if parsed.path == "/api/health":
            voices = available_voices()
            payload = json.dumps(
                {"ok": bool(voices), "engines": list({v["engine"] for v in voices}), "voices": voices},
                ensure_ascii=False,
            ).encode("utf-8")
            self.send_response(200)
            self.send_cors_headers()
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)
            return

        if parsed.path == "/api/tts":
            qs = parse_qs(parsed.query)
            text = (qs.get("text", [""])[0]).strip()
            voice = qs.get("voice", ["svetlana"])[0]
            try:
                rate = float(qs.get("rate", ["1.0"])[0])
            except ValueError:
                rate = 1.0
            self._handle_tts(text, voice, rate)
            return

        return super().do_GET()

    def do_POST(self):
        parsed = urlparse(self.path)
        if parsed.path != "/api/tts":
            self.send_response(404)
            self.send_cors_headers()
            self.end_headers()
            return

        try:
            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(min(length, 16384))
            body = json.loads(raw.decode("utf-8"))
            text = str(body.get("text", "")).strip()
            voice = str(body.get("voice", "svetlana"))
            rate = float(body.get("rate", 1.0))
        except Exception:
            self.send_response(400)
            self.send_cors_headers()
            self.end_headers()
            return

        self._handle_tts(text, voice, rate)

    def _handle_tts(self, text: str, voice: str, rate: float):
        if not text or len(text) > 1500:
            self.send_response(400)
            self.send_cors_headers()
            self.end_headers()
            return
        try:
            ctype, audio = synthesize_audio(text, voice, rate)
            self.send_response(200)
            self.send_cors_headers()
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(audio)))
            self.send_header("Cache-Control", "public, max-age=3600")
            self.end_headers()
            self.wfile.write(audio)
        except Exception as e:
            err = json.dumps({"error": str(e)}).encode("utf-8")
            self.send_response(502)
            self.send_cors_headers()
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(err)))
            self.end_headers()
            self.wfile.write(err)


if __name__ == "__main__":
    voices = available_voices()
    if not voices:
        print("Не найден ни edge-tts, ни локальный Piper в site/.venv-tts!")
        sys.exit(1)
    server = ThreadingHTTPServer((HOST, PORT), VoiceSiteHandler)
    print(f"ProductsFlow Neural Voice Server запущен: http://{HOST}:{PORT}/index.html")
    print("Доступные голоса:", ", ".join(v["label"] for v in voices))
    print("Нажмите Ctrl+C для остановки.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nОстановлено.")

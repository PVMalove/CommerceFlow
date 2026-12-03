#!/usr/bin/env python3
"""
Локальный сервер нейросетевой озвучки для статического сайта ProductsFlow.
Использует Microsoft Edge Neural TTS (ru-RU-SvetlanaNeural / ru-RU-DmitryNeural) —
живой студийный русский голос прямо в Firefox / Chrome на Linux!

Запуск:
    python3 site/voice-server.py
После запуска:
    - Можно открыть сайт по http://127.0.0.1:8765/index.html
    - ИЛИ просто открыть любой .html через file:// — плеер автоматически найдёт
      локальный сервер озвучки на http://127.0.0.1:8765 (CORS включён).
"""

import asyncio
import hashlib
import json
import os
import sys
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
    print("Ошибка: пакет edge-tts не установлен.")
    print("Установите одной командой:")
    print(f"  python3 -m venv {SITE_DIR / '.venv-tts'} && {SITE_DIR / '.venv-tts' / 'bin' / 'pip'} install edge-tts")
    sys.exit(1)

HOST = os.environ.get("TTS_HOST", "127.0.0.1")
PORT = int(os.environ.get("TTS_PORT", "8765"))

VOICES = {
    "svetlana": ("ru-RU-SvetlanaNeural", "Светлана (Нейросеть ★)"),
    "dmitry": ("ru-RU-DmitryNeural", "Дмитрий (Нейросеть ★)"),
}

# LRU-кэш готовых MP3 фрагментов в памяти (мгновенная перемотка назад/повтор)
CACHE_MAX = 250
AUDIO_CACHE: OrderedDict[str, bytes] = OrderedDict()


def rate_to_edge(rate_float: float) -> str:
    rate_float = max(0.7, min(1.6, rate_float))
    pct = int(round((rate_float - 1.0) * 100))
    return f"+{pct}%" if pct >= 0 else f"{pct}%"


async def synthesize_mp3(text: str, voice_key: str, rate_float: float) -> bytes:
    voice_id = VOICES.get(voice_key, VOICES["svetlana"])[0]
    rate_str = rate_to_edge(rate_float)
    cache_key = hashlib.sha256(f"{voice_id}|{rate_str}|{text}".encode("utf-8")).hexdigest()

    if cache_key in AUDIO_CACHE:
        AUDIO_CACHE.move_to_end(cache_key)
        return AUDIO_CACHE[cache_key]

    communicate = edge_tts.Communicate(text, voice_id, rate=rate_str)
    chunks = []
    async for chunk in communicate.stream():
        if chunk["type"] == "audio":
            chunks.append(chunk["data"])
    audio = b"".join(chunks)

    if audio:
        AUDIO_CACHE[cache_key] = audio
        while len(AUDIO_CACHE) > CACHE_MAX:
            AUDIO_CACHE.popitem(last=False)
    return audio


class VoiceSiteHandler(SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=str(SITE_DIR), **kwargs)

    def log_message(self, format, *args):
        # Тихий лог — не засоряем терминал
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
            payload = json.dumps(
                {
                    "ok": True,
                    "engine": "edge-tts",
                    "voices": [
                        {"id": k, "label": label} for k, (_, label) in VOICES.items()
                    ],
                },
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
            audio = asyncio.run(synthesize_mp3(text, voice, rate))
            self.send_response(200)
            self.send_cors_headers()
            self.send_header("Content-Type", "audio/mpeg")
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
    server = ThreadingHTTPServer((HOST, PORT), VoiceSiteHandler)
    print(f"ProductsFlow Neural Voice Server запущен: http://{HOST}:{PORT}/index.html")
    print("Голоса: Светлана (ru-RU-SvetlanaNeural), Дмитрий (ru-RU-DmitryNeural)")
    print("Нажмите Ctrl+C для остановки.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nОстановлено.")

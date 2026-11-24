"""Изолированный HTTP-адаптер локальной многоязычной модели Whisper."""

import asyncio
import json
import os
import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory

from fastapi import FastAPI, HTTPException, Request

app = FastAPI(docs_url=None, redoc_url=None, openapi_url=None)
decode = asyncio.Lock()
MAX_BYTES = 8 * 1024 * 1024
MAX_SECONDS = 120
MODEL_DIR = Path(os.getenv("WHISPER_MODEL_DIR", "/models"))
MODEL_NAME = os.getenv("WHISPER_MODEL", "small")
SUPPORT_LANGUAGES = ("ru", "hy")


class UnreadableAudio(ValueError):
    """Размер, формат или длительность записи не поддерживаются."""


def container_type(header: bytes) -> str:
    if header.startswith(b"OggS"):
        return "ogg"
    if header.startswith(b"RIFF") and header[8:12] == b"WAVE":
        return "wav"
    if header.startswith(b"\x1a\x45\xdf\xa3"):
        return "matroska"
    if header[4:8] == b"ftyp":
        return "mov"
    if header.startswith(b"ID3") or (
        len(header) > 1 and header[0] == 255 and header[1] & 224 == 224
    ):
        return "mp3"
    raise UnreadableAudio()


def transcribe(path: Path, folder: Path) -> str:
    with path.open("rb") as stream:
        mechanism = container_type(stream.read(12))

    wav = folder / "sanitized.wav"
    try:
        probe = subprocess.run(
            [
                "ffprobe",
                "-v",
                "error",
                "-protocol_whitelist",
                "file,pipe",
                "-f",
                mechanism,
                "-show_entries",
                "format=duration",
                "-of",
                "default=noprint_wrappers=1:nokey=1",
                str(path),
            ],
            capture_output=True,
            text=True,
            check=True,
            timeout=8,
        )
        duration = float(probe.stdout.strip())
        if not 0 < duration <= MAX_SECONDS:
            raise UnreadableAudio()
        subprocess.run(
            [
                "ffmpeg",
                "-nostdin",
                "-v",
                "error",
                "-protocol_whitelist",
                "file,pipe",
                "-f",
                mechanism,
                "-i",
                str(path),
                "-map",
                "0:a:0",
                "-t",
                str(MAX_SECONDS),
                "-ac",
                "1",
                "-ar",
                "16000",
                "-c:a",
                "pcm_s16le",
                str(wav),
            ],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=True,
            timeout=10,
        )
    except (
        subprocess.CalledProcessError,
        subprocess.TimeoutExpired,
        ValueError,
    ) as exc:
        raise UnreadableAudio() from exc

    model = MODEL_DIR / f"{MODEL_NAME}.pt"
    if not model.is_file():
        raise FileNotFoundError("Whisper model has not been prepared.")
    subprocess.run(
        [
            sys.executable,
            __file__,
            str(wav),
            str(model),
            str(folder / "sanitized.json"),
        ],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        check=True,
        timeout=115,
    )
    result = json.loads((folder / "sanitized.json").read_text(encoding="utf-8"))
    text = result["text"].strip()
    if not 0 < len(text.encode("utf-16-le")) // 2 <= 10000:
        raise UnreadableAudio()
    return text


def decode_audio(wav: Path, weights: Path, output: Path) -> None:
    import torch  # type: ignore[import-not-found]
    import whisper  # type: ignore[import-not-found, import-untyped]

    torch.set_num_threads(2)
    model = whisper.load_model(str(weights), device="cpu")
    audio = whisper.load_audio(str(wav))
    sample = whisper.log_mel_spectrogram(
        whisper.pad_or_trim(audio), n_mels=model.dims.n_mels
    )
    _, scores = model.detect_language(sample)
    selected = max(SUPPORT_LANGUAGES, key=scores.__getitem__)
    result = model.transcribe(audio, language=selected, fp16=False, task="transcribe")
    output.write_text(
        json.dumps({"text": result["text"]}, ensure_ascii=False), encoding="utf-8"
    )


@app.get("/healthz")
async def health() -> dict[str, str]:
    if not (MODEL_DIR / f"{MODEL_NAME}.pt").is_file():
        raise HTTPException(status_code=503, detail="model_unavailable")
    return {"status": "ok"}


@app.post("/transcribe")
async def receive(request: Request) -> dict[str, str]:
    if decode.locked():
        raise HTTPException(status_code=503, detail="worker_busy")

    async with decode:
        with TemporaryDirectory(prefix="productsflow-voice-") as directory:
            folder = Path(directory)
            path = folder / "upload.dat"
            size = 0
            with path.open("wb") as stream:
                async for chunk in request.stream():
                    size += len(chunk)
                    if size > MAX_BYTES:
                        raise HTTPException(status_code=422, detail="invalid_audio")
                    stream.write(chunk)
            try:
                return {"text": await asyncio.to_thread(transcribe, path, folder)}
            except UnreadableAudio:
                raise HTTPException(status_code=422, detail="invalid_audio") from None
            except (OSError, subprocess.SubprocessError):
                raise HTTPException(
                    status_code=503, detail="transcription_unavailable"
                ) from None


if __name__ == "__main__":
    decode_audio(Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3]))

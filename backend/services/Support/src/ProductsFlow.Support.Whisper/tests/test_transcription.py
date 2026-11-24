import asyncio

import httpx
import pytest

from transcription import MAX_BYTES, UnreadableAudio, app, container_type


@pytest.mark.parametrize(
    ("header", "demuxer"),
    [
        (b"OggS", "ogg"),
        (b"RIFF\x00\x00\x00\x00WAVE", "wav"),
        (b"\x1a\x45\xdf\xa3", "matroska"),
        (b"\x00\x00\x00\x18ftyp", "mov"),
        (b"ID3", "mp3"),
    ],
)
def test_selects_only_supported_demuxers(header: bytes, demuxer: str) -> None:
    assert container_type(header) == demuxer


def test_rejects_external_playlist_before_ffmpeg() -> None:
    with pytest.raises(UnreadableAudio):
        container_type(b"#EXTM3U\nfile:///etc/passwd")


@pytest.mark.parametrize("body", [b"#EXTM3U\n", b"A" * (MAX_BYTES + 1)])
def test_rejects_invalid_or_oversized_upload(body: bytes) -> None:
    async def post() -> httpx.Response:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url="http://test"
        ) as client:
            return await client.post("/transcribe", content=body)

    response = asyncio.run(post())
    assert response.status_code == 422
    assert response.json() == {"detail": "invalid_audio"}

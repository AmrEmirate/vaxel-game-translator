#!/usr/bin/env python3
"""
Vaxel Game Translator — Pack Builder CLI
Mengonversi file CSV/JSON dialog game (misal hasil ekspor LocresStudio / Game.locres)
menjadi Game Pack siap pakai: translations.db (SQLite + SHA-256 index) + profile.json + .zip.

Mendukung batch-translation otomatis EN -> ID menggunakan Google Gemini API
(mengambil GEMINI_API_KEY dari env atau /home/dgwolf/.credentials).
"""

import argparse
import csv
import hashlib
import json
import os
import re
import sqlite3
import urllib.request
import zipfile
from pathlib import Path


def normalize_text(text: str) -> str:
    stripped = re.sub(r"<[^>]+>", "", text)
    return re.sub(r"\s+", " ", stripped.strip())


def compute_sha256(text: str) -> str:
    normalized = normalize_text(text)
    return hashlib.sha256(normalized.encode("utf-8")).hexdigest().lower()


def load_gemini_key() -> str | None:
    if key := os.environ.get("GEMINI_API_KEY"):
        return key.strip()
    cred_path = Path("/home/dgwolf/.credentials")
    if cred_path.exists():
        for line in cred_path.read_text(encoding="utf-8").splitlines():
            if line.startswith("GEMINI_API_KEY="):
                return line.split("=", 1)[1].strip().strip('"')
    return None


def translate_batch_gemini(texts: list[str], api_key: str) -> list[str]:
    if not texts:
        return []

    prompt = (
        "Translate the following video game dialogue lines from English to natural, "
        "conversational Indonesian. Keep character names and formatting tags intact. "
        "Return ONLY a JSON array of translated strings in the exact same order.\n\n"
        + json.dumps(texts, ensure_ascii=False)
    )
    url = (
        "https://generativelanguage.googleapis.com/v1beta/models/"
        f"gemini-2.0-flash:generateContent?key={api_key}"
    )
    payload = json.dumps({
        "contents": [{"parts": [{"text": prompt}]}],
        "generationConfig": {"responseMimeType": "application/json"},
    }).encode("utf-8")

    req = urllib.request.Request(
        url, data=payload, headers={"Content-Type": "application/json"}, method="POST"
    )
    with urllib.request.urlopen(req, timeout=60) as resp:
        data = json.loads(resp.read().decode("utf-8"))

    raw = data["candidates"][0]["content"]["parts"][0]["text"]
    translated = json.loads(raw)
    if not isinstance(translated, list) or len(translated) != len(texts):
        raise ValueError("Gemini response length mismatch")
    return [str(x) for x in translated]


def build_sqlite_db(db_path: Path, rows: list[tuple[str, str, str | None]]) -> int:
    if db_path.exists():
        db_path.unlink()

    conn = sqlite3.connect(str(db_path))
    try:
        conn.execute("""
            CREATE TABLE translations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                text_hash TEXT NOT NULL UNIQUE,
                source_text TEXT NOT NULL,
                target_text TEXT NOT NULL,
                context TEXT
            );
        """)
        conn.execute("CREATE INDEX idx_text_hash ON translations(text_hash);")

        count = 0
        for source, target, context in rows:
            if not source.strip() or not target.strip():
                continue
            h = compute_sha256(source)
            conn.execute(
                """
                INSERT INTO translations (text_hash, source_text, target_text, context)
                VALUES (?, ?, ?, ?)
                ON CONFLICT(text_hash) DO UPDATE SET
                    source_text = excluded.source_text,
                    target_text = excluded.target_text,
                    context = excluded.context
                """,
                (h, source.strip(), target.strip(), context),
            )
            count += 1

        conn.commit()
        return count
    finally:
        conn.close()


def main() -> None:
    parser = argparse.ArgumentParser(description="Build Game Translator Pack (.db + profile.json + .zip)")
    parser.add_argument("--input", required=True, help="Path to CSV (columns: source_text,target_text,context)")
    parser.add_argument("--game-id", required=True, help="Unique game ID, e.g. lis_remastered")
    parser.add_argument("--title", required=True, help="Game title")
    parser.add_argument("--process", required=True, help="Executable name, e.g. LIS.exe")
    parser.add_argument("--engine", default="unreal4", help="Engine name (unreal4, unity, creation, win32)")
    parser.add_argument("--anticheat", action="store_true", help="Set true for online games with Anti-Cheat")
    parser.add_argument("--adapter", default="ue4ss_subtitle_pipe", help="Hook adapter name")
    parser.add_argument("--out-dir", required=True, help="Output folder for pack files")
    parser.add_argument("--zip", action="store_true", help="Also bundle <game_id>_pack.zip")
    parser.add_argument("--auto-translate", action="store_true", help="Auto-translate empty target_text via Gemini API")
    args = parser.parse_args()

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    rows: list[tuple[str, str, str | None]] = []
    pending_indices: list[int] = []

    with open(args.input, "r", encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        for row in reader:
            src = (row.get("source_text") or "").strip()
            tgt = (row.get("target_text") or "").strip()
            ctx = (row.get("context") or "").strip() or None
            if not src:
                continue
            if not tgt:
                pending_indices.append(len(rows))
            rows.append((src, tgt, ctx))

    if args.auto_translate and pending_indices:
        api_key = load_gemini_key()
        if not api_key:
            raise RuntimeError("GEMINI_API_KEY tidak ditemukan di environment maupun /home/dgwolf/.credentials")
        batch_size = 25
        for i in range(0, len(pending_indices), batch_size):
            chunk_idx = pending_indices[i : i + batch_size]
            chunk_texts = [rows[idx][0] for idx in chunk_idx]
            translated = translate_batch_gemini(chunk_texts, api_key)
            for idx, tr in zip(chunk_idx, translated):
                src, _, ctx = rows[idx]
                rows[idx] = (src, tr, ctx)

    db_path = out_dir / "translations.db"
    inserted = build_sqlite_db(db_path, rows)

    profile = {
        "game_id": args.game_id,
        "title": args.title,
        "process_name": args.process,
        "engine": args.engine,
        "has_anticheat": bool(args.anticheat),
        "recommended_mode": "ocr_safe" if args.anticheat else "direct_hook",
        "hook_adapter": "windows_media_ocr" if args.anticheat else args.adapter,
        "version": "1.0.0",
        "entry_count": inserted,
    }
    profile_path = out_dir / "profile.json"
    profile_path.write_text(json.dumps(profile, indent=2, ensure_ascii=False), encoding="utf-8")

    if args.zip:
        zip_path = out_dir.parent / f"{args.game_id}_pack.zip"
        with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED) as zf:
            zf.write(profile_path, arcname="profile.json")
            zf.write(db_path, arcname="translations.db")
        print(f"Created zip: {zip_path}")

    print(f"Pack built: {out_dir} ({inserted} entries)")


if __name__ == "__main__":
    main()

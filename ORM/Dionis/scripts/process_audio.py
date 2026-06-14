"""
Dionis — Step 3: Audio Processing & Classification
====================================================
Processes audio files from a source directory:
  1. Uploads each file to MinIO (S3-compatible storage)
  2. Stores file metadata in MongoDB 'audio_files'
  3. Sends each file to the bird-classifier API
  4. Logs raw request/response in MinIO 'request-logs' bucket
  5. Stores classification results in MongoDB 'classification_results'

LO2 Minimal (10 pts): steps 1-2  (upload + metadata)
LO2 Desired (10 pts): steps 3-5  (classify + log + store results)

Usage:
    python scripts/process_audio.py [--config config.yaml] [--lat 46.0 --lng 15.0]
"""

import argparse
import hashlib
import json
import logging
import mimetypes
import sys
import time
import uuid
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

import requests
from requests.adapters import HTTPAdapter
from urllib3.util.retry import Retry

# Allow running this script directly from the project root
sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import (  # noqa: E402
    COLL_AUDIO,
    COLL_CLASSIFICATIONS,
    get_minio_client,
    get_mongo_db,
    load_config,
    setup_logging,
)

# ── Audio formats considered valid ───────────────────────────────────────────
_SUPPORTED_EXTENSIONS: set = {".wav", ".mp3", ".flac", ".ogg", ".m4a", ".aac", ".wma"}


# ═══════════════════════════════════════════════════════════════════════════════
#  Helpers
# ═══════════════════════════════════════════════════════════════════════════════

def _compute_sha256(file_path: Path, chunk_size: int = 64 * 1024) -> str:
    """Compute the SHA-256 hex digest of *file_path*."""
    hasher = hashlib.sha256()
    with open(file_path, "rb") as fh:
        while True:
            chunk = fh.read(chunk_size)
            if not chunk:
                break
            hasher.update(chunk)
    return hasher.hexdigest()


def _guess_content_type(file_path: Path) -> str:
    """Guess the MIME content-type for *file_path*, falling back to octet-stream."""
    mime, _ = mimetypes.guess_type(str(file_path))
    return mime or "application/octet-stream"


def _generate_object_key(filename: str) -> str:
    """Generate a unique MinIO object key: date_prefix/uuid4_filename."""
    date_prefix = datetime.now(timezone.utc).strftime("%Y-%m-%d")
    uid = uuid.uuid4().hex[:12]
    return f"{date_prefix}/{uid}_{filename}"


# ═══════════════════════════════════════════════════════════════════════════════
#  MinIO upload helpers
# ═══════════════════════════════════════════════════════════════════════════════

def _ensure_bucket(client: Any, bucket: str) -> None:
    """Create *bucket* in MinIO if it doesn't already exist."""
    logger = logging.getLogger(__name__)
    try:
        client.head_bucket(Bucket=bucket)
        logger.debug("Bucket '%s' already exists.", bucket)
    except Exception:
        logger.info("Creating bucket '%s' …", bucket)
        client.create_bucket(Bucket=bucket)


def _upload_file_to_minio(
    client: Any,
    file_path: Path,
    bucket: str,
    object_key: str,
) -> str:
    """Upload *file_path* to MinIO *bucket* under *object_key*.

    Returns the ETag of the uploaded object.
    """
    content_type = _guess_content_type(file_path)
    extra_args = {
        "ContentType": content_type,
        "Metadata": {
            "original-filename": file_path.name,
            "uploaded-at": datetime.now(timezone.utc).isoformat(),
        },
    }
    client.upload_file(
        str(file_path),
        bucket,
        object_key,
        ExtraArgs=extra_args,
    )
    # Retrieve ETag from the newly created object
    response = client.head_object(Bucket=bucket, Key=object_key)
    etag = response.get("ETag", "").strip('"')
    return etag


# ═══════════════════════════════════════════════════════════════════════════════
#  Classification API
# ═══════════════════════════════════════════════════════════════════════════════

def _build_session(
    max_retries: int = 3,
    backoff_factor: float = 0.5,
    status_forcelist: Tuple[int, ...] = (500, 502, 503, 504),
) -> requests.Session:
    """Create a requests.Session with retry logic."""
    session = requests.Session()
    retry = Retry(
        total=max_retries,
        backoff_factor=backoff_factor,
        status_forcelist=status_forcelist,
        allowed_methods={"POST"},
    )
    adapter = HTTPAdapter(max_retries=retry)
    session.mount("https://", adapter)
    session.mount("http://", adapter)
    return session


def _classify_audio(
    file_path: Path,
    api_url: str,
    timeout: int,
    max_retries: int,
) -> Dict[str, Any]:
    """Send *file_path* to the bird-classifier API and return the full response dict.

    The returned dict contains:
        - status_code: int
        - response_body: dict | str
        - duration_ms: float
        - error: str | None
    """
    logger = logging.getLogger(__name__)
    content_type = _guess_content_type(file_path)
    session = _build_session(max_retries=max_retries)

    start = time.perf_counter()
    result: Dict[str, Any] = {
        "status_code": 0,
        "response_body": None,
        "duration_ms": 0.0,
        "error": None,
    }

    try:
        with open(file_path, "rb") as fh:
            file_size = file_path.stat().st_size
            logger.debug("Sending %s (%d bytes) to classifier API …", file_path.name, file_size)
            response = session.post(
                api_url,
                files={"file": (file_path.name, fh, content_type)},
                timeout=timeout,
            )
        elapsed = (time.perf_counter() - start) * 1000.0
        result["status_code"] = response.status_code
        result["duration_ms"] = round(elapsed, 2)

        try:
            result["response_body"] = response.json()
        except ValueError:
            result["response_body"] = response.text

        logger.info(
            "Classifier API → %d (%s) in %.0f ms",
            response.status_code,
            "OK" if response.ok else "FAIL",
            elapsed,
        )
    except requests.RequestException as exc:
        elapsed = (time.perf_counter() - start) * 1000.0
        result["duration_ms"] = round(elapsed, 2)
        result["error"] = str(exc)
        logger.error("Classifier API request failed: %s", exc)

    return result


# ═══════════════════════════════════════════════════════════════════════════════
#  Request log storage (MinIO)
# ═══════════════════════════════════════════════════════════════════════════════

def _store_request_log(
    client: Any,
    log_bucket: str,
    audio_object_key: str,
    api_url: str,
    api_result: Dict[str, Any],
) -> str:
    """Store a JSON request-log object in MinIO.

    Returns the MinIO object key of the stored log.
    """
    # Strip any leading date-prefix folder for a clean log key
    base = audio_object_key.rsplit("/", 1)[-1] if "/" in audio_object_key else audio_object_key
    stem = base.rsplit(".", 1)[0] if "." in base else base
    log_object_key = f"logs/classify/{stem}_{uuid.uuid4().hex[:8]}_request_log.json"

    log_entry = {
        "timestamp": datetime.now(timezone.utc).isoformat(),
        "request": {
            "url": api_url,
            "method": "POST",
            "audio_object_key": audio_object_key,
        },
        "response": {
            "status_code": api_result["status_code"],
            "body": api_result["response_body"],
            "duration_ms": api_result["duration_ms"],
            "error": api_result.get("error"),
        },
    }

    log_bytes = json.dumps(log_entry, indent=2, ensure_ascii=False).encode("utf-8")
    client.put_object(
        Bucket=log_bucket,
        Key=log_object_key,
        Body=log_bytes,
        ContentType="application/json",
        ContentLength=len(log_bytes),
    )

    logger = logging.getLogger(__name__)
    logger.debug("Request log stored: %s", log_object_key)
    return log_object_key


# ═══════════════════════════════════════════════════════════════════════════════
#  Index creation
# ═══════════════════════════════════════════════════════════════════════════════

def _ensure_indexes(audio_col, class_col) -> None:
    """Create indexes on audio_files and classification_results (idempotent)."""
    logger = logging.getLogger(__name__)
    logger.info("Ensuring indexes …")

    # audio_files: unique content_hash + geospatial
    audio_col.create_index("content_hash", unique=True, background=True)
    audio_col.create_index([("location", "2dsphere")], background=True)
    audio_col.create_index("uploaded_at", background=True)

    # classification_results: reference lookup + score sort
    class_col.create_index(
        [("audio_file_id", 1), ("species_name", 1)],
        background=True,
    )
    class_col.create_index("classified_at", background=True)

    logger.info("Indexes ready.")


# ═══════════════════════════════════════════════════════════════════════════════
#  Main processing logic
# ═══════════════════════════════════════════════════════════════════════════════

def process_audio(
    config: Dict[str, Any],
    *,
    latitude: Optional[float] = None,
    longitude: Optional[float] = None,
    source_dir_override: Optional[str] = None,
) -> Dict[str, int]:
    """Run the audio processing and classification pipeline.

    Parameters:
        config:    Parsed configuration dict.
        latitude:  Default latitude override for all processed files.
        longitude: Default longitude override for all processed files.

    Returns:
        Dict with counts: {'processed': int, 'uploaded': int, 'classified': int,
                           'skipped_duplicate': int, 'skipped_format': int, 'errors': int}.
    """
    logger = setup_logging(name="process_audio", config=config)

    audio_cfg = config.get("audio", {})
    minio_cfg = config["minio"]
    class_cfg = config.get("classification", {})

    # ── Resolve the audio source directory ─────────────────────────────
    if source_dir_override:
        source_dir = Path(source_dir_override).resolve()
    else:
        source_dir_raw: str = audio_cfg.get("source_dir", "./data/audio")
        source_dir = Path(source_dir_raw)
        if not source_dir.is_absolute():
            source_dir = Path(__file__).resolve().parent.parent / source_dir_raw
        source_dir = source_dir.resolve()

    if not source_dir.is_dir():
        logger.warning("Audio source directory does not exist: %s", source_dir)
        Path("output/.audio_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.audio_done").touch()
        return {"processed": 0, "uploaded": 0, "classified": 0,
                "skipped_duplicate": 0, "skipped_format": 0, "errors": 0}

    # ── Determine location (CLI override > config > None) ──────────────
    if latitude is None:
        raw_lat = audio_cfg.get("default_latitude")
        latitude = float(raw_lat) if raw_lat is not None else None
    if longitude is None:
        raw_lng = audio_cfg.get("default_longitude")
        longitude = float(raw_lng) if raw_lng is not None else None

    if latitude is None or longitude is None:
        logger.warning(
            "No latitude/longitude provided — audio files will be stored "
            "without a location. Use --lat/--lng or set defaults in config."
        )

    # ── Supported formats ──────────────────────────────────────────────
    supported: List[str] = audio_cfg.get(
        "supported_formats",
        [".wav", ".mp3", ".flac", ".ogg", ".m4a"],
    )
    supported_lower = {ext.lower() for ext in supported}

    # ── MongoDB setup ──────────────────────────────────────────────────
    db = get_mongo_db(config)
    audio_col = db[COLL_AUDIO]
    class_col = db[COLL_CLASSIFICATIONS]
    _ensure_indexes(audio_col, class_col)

    # ── MinIO setup ────────────────────────────────────────────────────
    minio_client = get_minio_client(config)
    audio_bucket: str = minio_cfg.get("audio_bucket", "bird-audio")
    log_bucket: str = minio_cfg.get("logs_bucket", "request-logs")
    _ensure_bucket(minio_client, audio_bucket)
    _ensure_bucket(minio_client, log_bucket)

    # ── Classification API settings ────────────────────────────────────
    api_url: str = class_cfg.get("api_url", "https://aves.regoch.net/api/classify")
    api_timeout: int = int(class_cfg.get("timeout", 30))
    api_max_retries: int = int(class_cfg.get("max_retries", 3))
    min_confidence: float = float(class_cfg.get("min_confidence", 0.5))

    # ── Scan directory for audio files ─────────────────────────────────
    all_files = sorted(
        [f for f in source_dir.iterdir() if f.is_file() and f.suffix.lower() in supported_lower],
        key=lambda f: f.name,
    )
    logger.info(
        "Found %d audio file(s) in %s (supported: %s).",
        len(all_files),
        source_dir,
        ", ".join(sorted(supported_lower)),
    )

    # ── Counters ───────────────────────────────────────────────────────
    processed = 0
    uploaded = 0
    classified = 0
    skipped_duplicate = 0
    skipped_format = 0
    errors = 0

    for file_path in all_files:
        processed += 1
        logger.info("-" * 60)
        logger.info("[%d/%d] Processing: %s", processed, len(all_files), file_path.name)

        # ── Compute hash ───────────────────────────────────────────────
        try:
            content_hash = _compute_sha256(file_path)
        except OSError as exc:
            logger.error("Failed to read file %s: %s", file_path.name, exc)
            errors += 1
            continue

        # ── Deduplication check ────────────────────────────────────────
        if audio_col.find_one({"content_hash": content_hash}) is not None:
            logger.info("Skipping duplicate (hash already exists): %s", content_hash[:12])
            skipped_duplicate += 1
            continue

        # ── Upload to MinIO ────────────────────────────────────────────
        object_key = _generate_object_key(file_path.name)
        try:
            etag = _upload_file_to_minio(minio_client, file_path, audio_bucket, object_key)
            logger.info("Uploaded → %s/%s  (ETag: %s)", audio_bucket, object_key, etag[:16])
        except Exception as exc:
            logger.error("MinIO upload failed for %s: %s", file_path.name, exc)
            errors += 1
            continue

        # ── Store audio metadata in MongoDB ────────────────────────────
        file_size = file_path.stat().st_size
        audio_doc: Dict[str, Any] = {
            "object_key": object_key,
            "original_filename": file_path.name,
            "file_size_bytes": file_size,
            "content_hash": content_hash,
            "content_type": _guess_content_type(file_path),
            "minio_bucket": audio_bucket,
            "minio_etag": etag,
            "uploaded_at": datetime.now(timezone.utc),
        }

        if latitude is not None and longitude is not None:
            audio_doc["latitude"] = latitude
            audio_doc["longitude"] = longitude
            audio_doc["location"] = {
                "type": "Point",
                "coordinates": [longitude, latitude],
            }

        try:
            insert_result = audio_col.insert_one(audio_doc)
            audio_file_id = insert_result.inserted_id
            logger.debug("MongoDB audio_files _id: %s", audio_file_id)
            uploaded += 1
        except Exception as exc:
            logger.error("MongoDB insert failed for %s: %s", file_path.name, exc)
            # Don't leave orphaned MinIO objects if we have no DB record
            # (best-effort cleanup)
            try:
                minio_client.delete_object(Bucket=audio_bucket, Key=object_key)
            except Exception:
                pass
            errors += 1
            continue

        # ── Classify via API ───────────────────────────────────────────
        logger.info("Sending to classifier: %s", api_url)
        api_result = _classify_audio(file_path, api_url, api_timeout, api_max_retries)

        # ── Store request log in MinIO ─────────────────────────────────
        log_key: Optional[str] = None
        try:
            log_key = _store_request_log(
                minio_client,
                log_bucket,
                object_key,
                api_url,
                api_result,
            )
        except Exception as exc:
            logger.warning("Failed to store request log: %s", exc)

        # ── Parse classification results ───────────────────────────────
        if api_result["error"] is not None:
            logger.error("Classification failed for %s: %s", file_path.name, api_result["error"])
            errors += 1
            continue

        if api_result["status_code"] != 200:
            logger.warning(
                "API returned non-200 for %s: %d",
                file_path.name,
                api_result["status_code"],
            )
            # Still attempt to parse the body if it looks like JSON
            if not isinstance(api_result.get("response_body"), (dict, list)):
                errors += 1
                continue

        response_body = api_result["response_body"]

        # Normalise: the API might return a list of predictions or a single dict
        predictions: List[Dict[str, Any]] = []
        if isinstance(response_body, list):
            predictions = response_body
        elif isinstance(response_body, dict):
            # Possible envelope patterns:
            #   {"results": [...]}  or  {"predictions": [...]}  or  {"classification": [...]}
            if "results" in response_body:
                predictions = response_body["results"]
            elif "predictions" in response_body:
                predictions = response_body["predictions"]
            elif "classification" in response_body:
                predictions = response_body["classification"]
            elif "species" in response_body or "species_name" in response_body:
                predictions = [response_body]

        # ── Store classification results ───────────────────────────────
        stored_predictions = 0
        for pred in predictions:
            if not isinstance(pred, dict):
                continue

            species_name = pred.get("species_name") or pred.get("scientific_name") or pred.get("common_name") or pred.get("species") or pred.get("name", "")
            if not species_name:
                logger.debug("Skipping prediction without species name: %s", pred)
                continue

            confidence_raw = pred.get("confidence") or pred.get("confidence_score") or pred.get("score", 0.0)
            try:
                confidence = float(confidence_raw)
            except (TypeError, ValueError):
                confidence = 0.0

            if confidence < min_confidence:
                logger.debug(
                    "Skipping low-confidence prediction: %s (%.2f < %.2f)",
                    species_name,
                    confidence,
                    min_confidence,
                )
                continue

            classification_doc: Dict[str, Any] = {
                "audio_file_id": audio_file_id,
                "species_name": str(species_name).strip(),
                "confidence_score": confidence,
                "classification_raw": pred,
                "request_log_key": log_key,
                "classified_at": datetime.now(timezone.utc),
            }

            # Optional link: taxonomy_id if provided by API
            if "taxonomy_id" in pred:
                classification_doc["taxonomy_id"] = str(pred["taxonomy_id"])

            try:
                class_col.insert_one(classification_doc)
                stored_predictions += 1
                classified += 1
            except Exception as exc:
                logger.error("Failed to store classification for %s: %s", species_name, exc)

        logger.info(
            "File %s: %d prediction(s) stored (of %d returned).",
            file_path.name,
            stored_predictions,
            len(predictions),
        )

    # ── Summary ────────────────────────────────────────────────────────
    logger.info("=" * 60)
    logger.info(
        "Processing complete: %d scanned, %d uploaded, %d classified, "
        "%d duplicate(s) skipped, %d format-skipped, %d errors.",
        processed,
        uploaded,
        classified,
        skipped_duplicate,
        skipped_format,
        errors,
    )
    # Create Snakemake output flag
    Path("output/.audio_done").parent.mkdir(parents=True, exist_ok=True)
    Path("output/.audio_done").touch()
    return {
        "processed": processed,
        "uploaded": uploaded,
        "classified": classified,
        "skipped_duplicate": skipped_duplicate,
        "skipped_format": skipped_format,
        "errors": errors,
    }


# ═══════════════════════════════════════════════════════════════════════════════
#  CLI entry point
# ═══════════════════════════════════════════════════════════════════════════════

def main() -> None:
    parser = argparse.ArgumentParser(
        description="Step 3 — Process audio files: upload to MinIO → classify via API → store results",
    )
    parser.add_argument(
        "--config",
        default="config.yaml",
        help="Path to YAML configuration file (default: config.yaml)",
    )
    parser.add_argument(
        "--lat",
        type=float,
        default=None,
        help="Latitude override for all processed audio files (WGS-84)",
    )
    parser.add_argument(
        "--lng",
        "--lon",
        type=float,
        default=None,
        dest="lng",
        help="Longitude override for all processed audio files (WGS-84)",
    )
    parser.add_argument(
        "--source-dir",
        type=str,
        default=None,
        help="Override the audio source directory (default: from config)",
    )
    args = parser.parse_args()

    config = load_config(args.config)
    process_audio(
        config,
        latitude=args.lat,
        longitude=args.lng,
        source_dir_override=args.source_dir,
    )


if __name__ == "__main__":
    main()

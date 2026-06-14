"""Shared utilities for MongoDB, MinIO, logging, and config."""

import logging
import os
import sys
from pathlib import Path
from typing import Any, Dict, List, Optional

import yaml
from boto3 import client as boto3_client
from pymongo import MongoClient
from pymongo.database import Database

# ── Collection name constants ──────────────────────────────────────────────
COLL_SPECIES = "bird_species"
COLL_OBSERVATIONS = "observations"
COLL_AUDIO = "audio_files"
COLL_CLASSIFICATIONS = "classification_results"

# ── Config cache (module-level, populated on first load_config call) ───────
_config: Optional[Dict[str, Any]] = None


# ═══════════════════════════════════════════════════════════════════════════
#  Configuration
# ═══════════════════════════════════════════════════════════════════════════

# Map of config path → environment variable (dot-notation path → ENV_VAR)
_ENV_MAP: Dict[str, str] = {
    "mongodb.uri":                 "MONGODB_URI",
    "mongodb.database":            "MONGODB_DATABASE",
    "minio.endpoint":              "MINIO_ENDPOINT",
    "minio.access_key":            "MINIO_ACCESS_KEY",
    "minio.secret_key":            "MINIO_SECRET_KEY",
    "minio.secure":                "MINIO_SECURE",
    "minio.audio_bucket":          "MINIO_AUDIO_BUCKET",
    "minio.logs_bucket":           "MINIO_LOGS_BUCKET",
    "kafka.bootstrap_servers":     "KAFKA_BOOTSTRAP_SERVERS",
    "kafka.topic":                 "KAFKA_TOPIC",
    "kafka.consumer_group":        "KAFKA_CONSUMER_GROUP",
    "kafka.auto_offset_reset":     "KAFKA_AUTO_OFFSET_RESET",
    "kafka.consumer_timeout_ms":   "KAFKA_CONSUMER_TIMEOUT_MS",
    "scraping.base_url":           "SCRAPING_BASE_URL",
    "scraping.skip_if_exists":     "SCRAPING_SKIP_IF_EXISTS",
    "scraping.request_delay_sec":  "SCRAPING_REQUEST_DELAY_SEC",
    "classification.api_url":      "CLASSIFICATION_API_URL",
    "classification.timeout":      "CLASSIFICATION_TIMEOUT",
    "classification.max_retries":  "CLASSIFICATION_MAX_RETRIES",
    "classification.min_confidence": "CLASSIFICATION_MIN_CONFIDENCE",
    "audio.source_dir":            "AUDIO_SOURCE_DIR",
    "audio.default_latitude":      "AUDIO_DEFAULT_LATITUDE",
    "audio.default_longitude":     "AUDIO_DEFAULT_LONGITUDE",
    "output.csv_path":             "OUTPUT_CSV_PATH",
    "output.fuzzy_threshold":      "OUTPUT_FUZZY_THRESHOLD",
    "output.min_confidence":       "OUTPUT_MIN_CONFIDENCE",
    "logging.level":               "LOGGING_LEVEL",
    "logging.file":                "LOGGING_FILE",
}


def _deep_get(d: Dict[str, Any], dotted_key: str) -> Any:
    """Retrieve a nested dict value by dot-separated key path."""
    keys = dotted_key.split(".")
    for k in keys:
        if not isinstance(d, dict):
            return None
        d = d.get(k)
        if d is None:
            return None
    return d


def _deep_set(d: Dict[str, Any], dotted_key: str, value: Any) -> None:
    """Set a nested dict value by dot-separated key path, creating intermediate dicts."""
    keys = dotted_key.split(".")
    for k in keys[:-1]:
        if k not in d or not isinstance(d[k], dict):
            d[k] = {}
        d = d[k]
    d[keys[-1]] = value


def _coerce_type(original: Any, env_str: str) -> Any:
    """Convert the environment string to the same type as *original*."""
    if original is None:
        return env_str
    if isinstance(original, bool):
        return env_str.lower() in ("true", "1", "yes")
    if isinstance(original, int):
        return int(env_str)
    if isinstance(original, float):
        return float(env_str)
    if isinstance(original, list):
        # Comma-separated list in env var
        return [item.strip() for item in env_str.split(",") if item.strip()]
    return env_str


def load_config(config_path: str = "config.yaml") -> Dict[str, Any]:
    """Load YAML configuration and overlay environment variable overrides.

    The config file is resolved relative to *this file's* parent directory
    (i.e. the project root) unless *config_path* is already absolute.

    Returns a dict that can be cached for the lifetime of the process.
    """
    global _config
    if _config is not None:
        return _config

    # Resolve path relative to the project root (one level above scripts/)
    if not Path(config_path).is_absolute():
        project_root = Path(__file__).resolve().parent.parent
        resolved = project_root / config_path
    else:
        resolved = Path(config_path)

    if not resolved.exists():
        raise FileNotFoundError(f"Configuration file not found: {resolved}")

    with open(resolved, "r", encoding="utf-8") as fh:
        config: Dict[str, Any] = yaml.safe_load(fh)

    # Apply environment variable overrides
    for dotted_key, env_var in _ENV_MAP.items():
        env_val = os.environ.get(env_var)
        if env_val is not None:
            original = _deep_get(config, dotted_key)
            coerced = _coerce_type(original, env_val)
            _deep_set(config, dotted_key, coerced)

    _config = config
    return _config


# ═══════════════════════════════════════════════════════════════════════════
#  MongoDB
# ═══════════════════════════════════════════════════════════════════════════

def get_mongo_client(config: Optional[Dict[str, Any]] = None) -> MongoClient:
    """Create and return a pymongo MongoClient with connection pooling.

    The client is created once per call; reuse the returned client
    for the lifetime of your script.
    """
    if config is None:
        config = load_config()
    uri = config["mongodb"]["uri"]
    return MongoClient(uri)


def get_mongo_db(config: Optional[Dict[str, Any]] = None) -> Database:
    """Return the Dionis database handle from MongoDB."""
    if config is None:
        config = load_config()
    client = get_mongo_client(config)
    db_name = config["mongodb"]["database"]
    return client[db_name]


# ═══════════════════════════════════════════════════════════════════════════
#  MinIO / S3
# ═══════════════════════════════════════════════════════════════════════════

def get_minio_client(config: Optional[Dict[str, Any]] = None):
    """Create and return a boto3 S3 client configured for MinIO.

    Returns boto3.client('s3') with endpoint URL pointing to MinIO.
    """
    if config is None:
        config = load_config()
    cfg = config["minio"]
    endpoint = cfg["endpoint"]
    secure = cfg.get("secure", False)
    scheme = "https" if secure else "http"
    return boto3_client(
        "s3",
        endpoint_url=f"{scheme}://{endpoint}",
        aws_access_key_id=cfg["access_key"],
        aws_secret_access_key=cfg["secret_key"],
    )


def ensure_minio_bucket(minio_client, bucket_name: str) -> None:
    """Create the MinIO/S3 bucket if it does not already exist."""
    try:
        minio_client.head_bucket(Bucket=bucket_name)
    except Exception:
        minio_client.create_bucket(Bucket=bucket_name)


def ensure_minio_buckets(minio_client, config: Optional[Dict[str, Any]] = None) -> None:
    """Create both audio and logs buckets if they don't exist."""
    if config is None:
        config = load_config()
    audio_bucket = config["minio"]["audio_bucket"]
    logs_bucket = config["minio"]["logs_bucket"]
    ensure_minio_bucket(minio_client, audio_bucket)
    ensure_minio_bucket(minio_client, logs_bucket)


# ═══════════════════════════════════════════════════════════════════════════
#  Logging
# ═══════════════════════════════════════════════════════════════════════════

def setup_logging(
    name: Optional[str] = None,
    log_file: Optional[str] = None,
    config: Optional[Dict[str, Any]] = None,
) -> logging.Logger:
    """Configure structured logging with timestamps.

    Args:
        name: Logger name (defaults to __name__ of the calling module when None).
        log_file: Path to log file. If None, reads from config.yaml (logging.file).
        config: Optional pre-loaded config dict.

    Returns a logging.Logger instance ready for use.
    """
    if config is None:
        config = load_config()
    if log_file is None:
        log_file = config.get("logging", {}).get("file", "./logs/pipeline.log")
    level_name = config.get("logging", {}).get("level", "INFO")

    logger = logging.getLogger(name or __name__)
    logger.setLevel(getattr(logging, level_name.upper(), logging.INFO))

    # Avoid adding duplicate handlers on repeated calls
    if logger.handlers:
        return logger

    fmt = logging.Formatter(
        "%(asctime)s | %(levelname)-8s | %(name)s | %(message)s",
        datefmt="%Y-%m-%d %H:%M:%S",
    )

    # Console handler
    console = logging.StreamHandler(sys.stdout)
    console.setFormatter(fmt)
    logger.addHandler(console)

    # File handler
    if log_file:
        log_path = Path(log_file)
        log_path.parent.mkdir(parents=True, exist_ok=True)
        file_handler = logging.FileHandler(str(log_path), encoding="utf-8")
        file_handler.setFormatter(fmt)
        logger.addHandler(file_handler)

    return logger


# ═══════════════════════════════════════════════════════════════════════════
#  Fuzzy matching
# ═══════════════════════════════════════════════════════════════════════════

def fuzzy_match(
    query: str,
    candidates: List[str],
    threshold: int = 80,
) -> List[Dict[str, Any]]:
    """Perform fuzzy string matching using rapidfuzz (thefuzz).

    Args:
        query: The search string.
        candidates: List of candidate strings to match against.
        threshold: Minimum similarity score (0-100) to include a match.

    Returns:
        List of dicts with keys: 'candidate', 'score', sorted descending by score.
    """
    try:
        from thefuzz import fuzz
    except ImportError:
        raise ImportError(
            "thefuzz is required for fuzzy matching. "
            "Install with: pip install thefuzz python-Levenshtein"
        )

    results = []
    for candidate in candidates:
        score = fuzz.ratio(query.lower(), candidate.lower())
        if score >= threshold:
            results.append({"candidate": candidate, "score": score})

    results.sort(key=lambda x: x["score"], reverse=True)
    return results


# ═══════════════════════════════════════════════════════════════════════════
#  Misc helpers
# ═══════════════════════════════════════════════════════════════════════════

def get_project_root() -> Path:
    """Return the absolute path to the Dionis project root (parent of scripts/)."""
    return Path(__file__).resolve().parent.parent

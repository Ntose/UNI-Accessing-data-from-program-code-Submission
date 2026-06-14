"""
Dionis — Step 2: Kafka Observation Consumer
============================================
Consumes bird-observation messages from a Kafka topic and stores them
in the MongoDB 'observations' collection.

Each message MUST contain:
    • taxonomy_id   — bird-species taxonomy identifier
    • longitude     — decimal longitude (WGS-84)
    • latitude      — decimal latitude  (WGS-84)

Any extra biological properties (body_size, body_temperature, migration_status,
flight_pattern, habitat, plumage_description, …) are stored in a flexible
*additional_data* sub-document.

Usage:
    python scripts/consume_kafka.py [--config config.yaml]
"""

import argparse
import json
import logging
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

from confluent_kafka import Consumer, KafkaError, KafkaException, TopicPartition

# Allow running this script directly from the project root
sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import (  # noqa: E402
    COLL_OBSERVATIONS,
    get_mongo_db,
    load_config,
    setup_logging,
)

# ── Required message fields (message is rejected if any are missing) ──────────
_REQUIRED_FIELDS: List[str] = ["taxonomy_id", "longitude", "latitude"]

# ── Known biological fields that become top-level keys ────────────────────────
_KNOWN_FIELDS: set = {
    "taxonomy_id",
    "longitude",
    "latitude",
    "observed_at",
    "observer_id",
    "observer_name",
    "observation_notes",
}


# ═══════════════════════════════════════════════════════════════════════════════
#  Message normalisation
# ═══════════════════════════════════════════════════════════════════════════════

def _validate_message(payload: Dict[str, Any], offset: int) -> Optional[str]:
    """Return an error message if *payload* is invalid, or None if valid."""
    if not isinstance(payload, dict):
        return f"offset {offset}: payload is not a JSON object"
    for field in _REQUIRED_FIELDS:
        if field not in payload or payload[field] is None:
            return f"offset {offset}: missing required field '{field}'"
    # Validate numeric coordinates
    try:
        float(payload["longitude"])
        float(payload["latitude"])
    except (TypeError, ValueError):
        return f"offset {offset}: longitude/latitude must be numeric"
    return None


def _normalise_observation(
    payload: Dict[str, Any],
    *,
    topic: str,
    partition: int,
    offset: int,
) -> Dict[str, Any]:
    """Convert a raw Kafka message payload into a canonical MongoDB document.

    Schema:
        {
            taxonomy_id: str,
            location: { type: "Point", coordinates: [lon, lat] },
            observed_at: datetime | None,
            observer_id: str | None,
            observer_name: str | None,
            observation_notes: str | None,
            additional_data: dict,          # all other biological properties
            source_topic: str,
            source_partition: int,
            source_offset: int,
            consumed_at: datetime,
        }
    """
    lon = float(payload["longitude"])
    lat = float(payload["latitude"])

    # Parse optional timestamp
    observed_at = None
    raw_ts = payload.get("observed_at") or payload.get("timestamp")
    if raw_ts is not None:
        try:
            # ISO-8601 string
            observed_at = datetime.fromisoformat(str(raw_ts).replace("Z", "+00:00"))
        except (ValueError, TypeError):
            logger = logging.getLogger(__name__)
            logger.debug("Could not parse observed_at value: %r", raw_ts)

    doc: Dict[str, Any] = {
        "taxonomy_id": str(payload["taxonomy_id"]).strip(),
        "location": {"type": "Point", "coordinates": [lon, lat]},
        "observed_at": observed_at,
        "observer_id": payload.get("observer_id"),
        "observer_name": payload.get("observer_name"),
        "observation_notes": payload.get("observation_notes"),
        "source_topic": topic,
        "source_partition": partition,
        "source_offset": offset,
        "consumed_at": datetime.now(timezone.utc),
    }

    # Collect any extra fields → additional_data
    extra = {}
    for key, value in payload.items():
        if key not in _KNOWN_FIELDS:
            extra[key] = value
    doc["additional_data"] = extra

    return doc


# ═══════════════════════════════════════════════════════════════════════════════
#  Index creation
# ═══════════════════════════════════════════════════════════════════════════════

def _ensure_indexes(collection) -> None:
    """Create required indexes on the observations collection (idempotent)."""
    logger = logging.getLogger(__name__)
    logger.info("Ensuring indexes on '%s' …", collection.name)
    # Single-field index on taxonomy_id for lookups
    collection.create_index("taxonomy_id", background=True)
    # Geospatial index for location-based queries
    collection.create_index([("location", "2dsphere")], background=True)
    # Compound index for deduplication (same source + offset = already stored)
    collection.create_index(
        [("source_topic", 1), ("source_partition", 1), ("source_offset", 1)],
        unique=True,
        background=True,
        name="source_offset_unique",
    )
    logger.info("Indexes ready.")


# ═══════════════════════════════════════════════════════════════════════════════
#  Main consumer logic
# ═══════════════════════════════════════════════════════════════════════════════

def consume_kafka(config: Dict[str, Any]) -> Dict[str, int]:
    """Consume all available messages from the configured Kafka topic.

    Returns:
        Dict with counts: {'consumed': int, 'skipped': int, 'errors': int}.
    """
    logger = setup_logging(name="consume_kafka", config=config)

    kafka_cfg = config["kafka"]
    bootstrap_servers: str = kafka_cfg["bootstrap_servers"]
    topic: str = kafka_cfg.get("topic", "bird-observations")
    group: str = kafka_cfg.get("consumer_group", "dionis-consumer")
    auto_offset: str = kafka_cfg.get("auto_offset_reset", "earliest")
    timeout_ms: int = int(kafka_cfg.get("consumer_timeout_ms", 30_000))

    logger.info("Connecting to Kafka broker(s): %s", bootstrap_servers)

    consumer_conf: Dict[str, Any] = {
        "bootstrap.servers": bootstrap_servers,
        "group.id": group,
        "auto.offset.reset": auto_offset,
        "enable.auto.commit": False,               # manual commit after each batch
        "session.timeout.ms": 30000,
        "max.poll.interval.ms": 300000,            # 5 min for slow processing
    }

    consumer = Consumer(consumer_conf)

    # ── MongoDB setup ────────────────────────────────────────────────────
    db = get_mongo_db(config)
    collection = db[COLL_OBSERVATIONS]
    _ensure_indexes(collection)

    # ── Subscribe ────────────────────────────────────────────────────────
    try:
        consumer.subscribe([topic])
        logger.info("Subscribed to topic '%s' (group '%s', offset reset: %s).",
                     topic, group, auto_offset)
    except KafkaException as exc:
        logger.error("Failed to subscribe: %s", exc)
        consumer.close()
        Path("output/.kafka_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.kafka_done").touch()
        return {"consumed": 0, "skipped": 0, "errors": 0}

    consumed = 0
    skipped = 0
    errors = 0
    batch_size = 10
    last_msg_time = datetime.now(timezone.utc)
    start_time = datetime.now(timezone.utc)  # overall timeout from start

    logger.info("Polling for messages (timeout after %.1f s of inactivity) …",
                timeout_ms / 1000.0)

    try:
        while True:
            msg = consumer.poll(timeout=1.0)  # 1-second poll interval

            if msg is None:
                # No message received within the poll window —
                # check if the overall timeout has elapsed.
                elapsed = (datetime.now(timezone.utc) - last_msg_time).total_seconds() * 1000
                total_elapsed = (datetime.now(timezone.utc) - start_time).total_seconds() * 1000
                if elapsed >= timeout_ms:
                    logger.info(
                        "No messages received for %.1f s — assuming end of stream.",
                        elapsed / 1000.0,
                    )
                    break
                # Also timeout if no messages ever arrived
                if consumed == 0 and total_elapsed >= timeout_ms:
                    logger.info(
                        "No messages on topic after %.1f s — finishing.",
                        total_elapsed / 1000.0,
                    )
                    break
                continue

            if msg.error():
                if msg.error().code() == KafkaError._PARTITION_EOF:
                    # Reached end of partition — not an error
                    logger.debug("Reached end of partition %d", msg.partition())
                    # Check overall timeout
                    elapsed = (datetime.now(timezone.utc) - last_msg_time).total_seconds() * 1000
                    if elapsed >= timeout_ms:
                        break
                    continue
                logger.error("Kafka error: %s", msg.error())
                errors += 1
                continue

            last_msg_time = datetime.now(timezone.utc)

            # ── Parse JSON ───────────────────────────────────────────────
            raw = msg.value()
            if raw is None:
                skipped += 1
                continue

            try:
                payload = json.loads(raw.decode("utf-8"))
            except (json.JSONDecodeError, UnicodeDecodeError) as exc:
                logger.warning("Skipping offset %d — invalid JSON: %s", msg.offset(), exc)
                skipped += 1
                continue

            # ── Validate ─────────────────────────────────────────────────
            err_msg = _validate_message(payload, msg.offset())
            if err_msg is not None:
                logger.warning("Skipping message: %s", err_msg)
                skipped += 1
                continue

            # ── Normalise & store ─────────────────────────────────────────
            doc = _normalise_observation(
                payload,
                topic=msg.topic(),
                partition=msg.partition(),
                offset=msg.offset(),
            )

            try:
                collection.update_one(
                    {
                        "source_topic": doc["source_topic"],
                        "source_partition": doc["source_partition"],
                        "source_offset": doc["source_offset"],
                    },
                    {"$setOnInsert": doc},
                    upsert=True,
                )
                consumed += 1
            except Exception as exc:
                logger.error("DB write error at offset %d: %s", msg.offset(), exc)
                errors += 1

            # ── Periodic commit ──────────────────────────────────────────
            if consumed > 0 and consumed % batch_size == 0:
                try:
                    consumer.commit(asynchronous=False)
                    logger.debug("Committed offsets after %d messages.", consumed)
                except KafkaException as exc:
                    logger.error("Commit failed: %s", exc)

    except KeyboardInterrupt:
        logger.info("Interrupted by user — committing offsets …")
    finally:
        # ── Final commit + cleanup ───────────────────────────────────────
        try:
            consumer.commit(asynchronous=False)
            logger.info("Final offset commit successful.")
        except KafkaException as exc:
            logger.error("Final commit failed: %s", exc)
        consumer.close()

    logger.info(
        "Kafka consumption finished: %d consumed, %d skipped, %d errors.",
        consumed,
        skipped,
        errors,
    )
    # Create Snakemake output flag
    Path("output/.kafka_done").parent.mkdir(parents=True, exist_ok=True)
    Path("output/.kafka_done").touch()
    return {"consumed": consumed, "skipped": skipped, "errors": errors}


# ═══════════════════════════════════════════════════════════════════════════════
#  CLI entry point
# ═══════════════════════════════════════════════════════════════════════════════

def main() -> None:
    parser = argparse.ArgumentParser(
        description="Step 2 — Consume bird-observation messages from Kafka → MongoDB",
    )
    parser.add_argument(
        "--config",
        default="config.yaml",
        help="Path to YAML configuration file (default: config.yaml)",
    )
    args = parser.parse_args()

    config = load_config(args.config)
    consume_kafka(config)


if __name__ == "__main__":
    main()

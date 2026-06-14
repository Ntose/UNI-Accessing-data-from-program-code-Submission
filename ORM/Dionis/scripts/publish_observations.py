"""
Dionis — Publish Test Observations to Kafka
Generates random bird sighting messages and sends them to Kafka.
Usage:  py scripts/publish_observations.py [--count 20]
"""

import argparse
import json
import random
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import get_mongo_db, load_config  # noqa: E402

HABITATS = ["forest", "wetland", "grassland", "urban", "mountain", "coastal", "savanna"]
STATUSES = ["resident", "migratory", "partial"]
BODY_PARTS = ["body_size", "weight", "wingspan", "body_temperature", "heart_rate"]


def generate(count: int) -> list:
    db = get_mongo_db(load_config())
    species = list(
        db.bird_species.find(
            {"taxonomy_id": {"$exists": True}},
            {"taxonomy_id": 1, "_id": 0},
        ).limit(count)
    )

    messages = []
    for s in species:
        msg = {
            "taxonomy_id": s["taxonomy_id"],
            "longitude": round(random.uniform(13.0, 16.0), 4),
            "latitude": round(random.uniform(45.5, 47.0), 4),
            "observed_at": f"2026-06-12T{random.randint(6,20):02d}:{random.randint(0,59):02d}:00Z",
            "observer_id": f"obs-{random.randint(1, 5):03d}",
        }
        # Add 2-4 random biological fields
        for field in random.sample(BODY_PARTS, random.randint(2, 4)):
            if field == "body_temperature":
                msg[field] = round(random.uniform(37.0, 42.0), 1)
            elif field == "heart_rate":
                msg[field] = round(random.uniform(200, 600), 0)
            else:
                msg[field] = round(random.uniform(10, 120), 1)
        msg["habitat"] = random.choice(HABITATS)
        msg["migration_status"] = random.choice(STATUSES)
        messages.append(msg)

    return messages


def main():
    parser = argparse.ArgumentParser(description="Publish test bird observations to Kafka")
    parser.add_argument("--count", type=int, default=20, help="Number of messages")
    parser.add_argument("--dry-run", action="store_true", help="Print messages without sending")
    args = parser.parse_args()

    messages = generate(args.count)

    if args.dry_run:
        print(json.dumps(messages, indent=2))
        return

    # Pipe to kafka-console-producer
    import subprocess

    kafka_input = "\n".join(json.dumps(m) for m in messages).encode("utf-8")
    proc = subprocess.run(
        [
            "docker", "exec", "-i", "dionis-kafka",
            "kafka-console-producer",
            "--bootstrap-server", "localhost:9092",
            "--topic", "bird-observations",
        ],
        input=kafka_input,
        capture_output=True,
        timeout=15,
    )

    if proc.returncode == 0:
        print(f"Published {len(messages)} observations to Kafka topic 'bird-observations'")
        # Create Snakemake output flag
        Path("output/.publish_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.publish_done").touch()
    else:
        print(f"Error: {proc.stderr.decode()}")
        sys.exit(1)


if __name__ == "__main__":
    main()

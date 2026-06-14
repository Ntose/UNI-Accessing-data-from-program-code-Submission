"""
Dionis — Web Dashboard
=======================
Flask-based web frontend for testing and monitoring the bird sightings pipeline.

Run:    py app.py
Access: http://localhost:5000
"""

import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

from flask import Flask, jsonify, render_template, request, Response
from werkzeug.utils import secure_filename

# Ensure scripts/ is importable
sys.path.insert(0, str(Path(__file__).resolve().parent / "scripts"))

from utils import (  # noqa: E402
    COLL_SPECIES,
    COLL_OBSERVATIONS,
    COLL_AUDIO,
    COLL_CLASSIFICATIONS,
    get_mongo_db,
    load_config,
)

app = Flask(__name__)
PROJECT_DIR = Path(__file__).resolve().parent


# ═══════════════════════════════════════════════════════════════════════════
#  Routes
# ═══════════════════════════════════════════════════════════════════════════


@app.route("/")
def index():
    """Main dashboard page."""
    return render_template("index.html")


@app.route("/api/status")
def api_status():
    """Get current pipeline status."""
    try:
        config = load_config()
        db = get_mongo_db(config)

        species_count = db[COLL_SPECIES].count_documents({})
        obs_count = db[COLL_OBSERVATIONS].count_documents({})
        audio_count = db[COLL_AUDIO].count_documents({})
        class_count = db[COLL_CLASSIFICATIONS].count_documents({})

        # Check flag files
        flags = {
            "scrape": Path("output/.scrape_done").exists(),
            "publish": Path("output/.publish_done").exists(),
            "kafka": Path("output/.kafka_done").exists(),
            "audio": Path("output/.audio_done").exists(),
            "report": Path(config["output"]["csv_path"]).exists(),
        }

        # Check services
        services = {
            k: _check_service(k, config)
            for k in ["mongodb", "minio", "kafka"]
        }

        return jsonify(
            {
                "collections": {
                    "species": species_count,
                    "observations": obs_count,
                    "audio_files": audio_count,
                    "classifications": class_count,
                },
                "flags": flags,
                "services": services,
                "audio_dir": {
                    "path": str(Path("data/audio").resolve()),
                    "file_count": len(list(Path("data/audio").glob("*.*")))
                    - 1,  # exclude .gitkeep
                },
            }
        )
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/species")
def api_species():
    """Get species list with audio attachment info (paginated, sortable)."""
    try:
        config = load_config()
        db = get_mongo_db(config)
        page = int(request.args.get("page", 1))
        per_page = int(request.args.get("per_page", 30))
        search = request.args.get("search", "").strip()
        sort_by = request.args.get("sort", "scientific_name")
        sort_dir = int(request.args.get("dir", "1"))

        # Whitelist sort columns
        allowed_sorts = {"scientific_name", "common_name", "family", "order", "class", "conservation_status", "rank", "audio_count"}
        if sort_by not in allowed_sorts:
            sort_by = "scientific_name"

        query = {}
        if search:
            query["$or"] = [
                {"taxonomy_id": {"$regex": search, "$options": "i"}},
                {"scientific_name": {"$regex": search, "$options": "i"}},
                {"common_name": {"$regex": search, "$options": "i"}},
                {"family": {"$regex": search, "$options": "i"}},
                {"order": {"$regex": search, "$options": "i"}},
            ]

        total = db[COLL_SPECIES].count_documents(query)

        projection = {
            "scientific_name": 1, "common_name": 1, "canonical_name": 1,
            "family": 1, "order": 1, "class": 1, "phylum": 1, "kingdom": 1,
            "genus": 1, "rank": 1, "conservation_status": 1, "taxonomy_id": 1,
            "scraped_at": 1,
        }

        # MongoDB-level sort (skip for computed fields like audio_count)
        mongo_sort = None if sort_by == "audio_count" else [(sort_by, sort_dir)]

        cursor = (
            db[COLL_SPECIES]
            .find(query, projection)
            .skip((page - 1) * per_page)
            .limit(per_page)
        )
        if mongo_sort:
            cursor = cursor.sort(mongo_sort)

        # Collect taxonomy_ids to check for audio files
        species_list = []
        tids = []
        for doc in cursor:
            doc["_id"] = str(doc["_id"])
            species_list.append(doc)
            if doc.get("taxonomy_id"):
                tids.append(doc["taxonomy_id"])

        # Get audio counts per species from classification_results
        audio_counts = {}
        if tids:
            pipeline = [
                {"$match": {"species_name": {"$exists": True}}},
                {"$group": {"_id": "$species_name", "count": {"$sum": 1}}},
            ]
            for r in db[COLL_CLASSIFICATIONS].aggregate(pipeline):
                audio_counts[r["_id"]] = r["count"]

        # Also check which scientific/common names appear in classifications
        class_names = set()
        for c in db[COLL_CLASSIFICATIONS].find({}, {"species_name": 1}):
            class_names.add(c.get("species_name", "").strip().lower())

        for s in species_list:
            sci = (s.get("scientific_name") or "").strip().lower()
            com = (s.get("common_name") or "").strip().lower()
            s["audio_count"] = audio_counts.get(s.get("scientific_name"), 0) or audio_counts.get(s.get("common_name"), 0) or (
                1 if sci in class_names or com in class_names else 0
            )

        # Sort by audio_count in Python if requested (it's not a MongoDB field)
        if sort_by == "audio_count":
            species_list.sort(key=lambda s: s.get("audio_count", 0), reverse=sort_dir == -1)

        return jsonify({
            "species": species_list, "total": total, "page": page, "per_page": per_page,
        })
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/run/<step>", methods=["POST"])
def api_run_step(step: str):
    """Trigger a pipeline step via Snakemake and return output."""

    step_rules = {
        "scrape": "scrape_species",
        "publish": "publish_observations",
        "kafka": "consume_kafka",
        "audio": "process_audio",
        "report": "generate_report",
        "full": "all",
    }

    if step not in step_rules:
        return jsonify({"error": f"Unknown step: {step}"}), 400

    _unlock_snakemake()

    snakefile = str(PROJECT_DIR / "Snakefile")
    cmd = [
        sys.executable, "-m", "snakemake",
        "--snakefile", snakefile,
        "--cores", "1",
    ]

    # Force re-run for individual steps (user explicitly asked for it)
    if step != "full":
        cmd.append("--force")

    cmd.append(step_rules[step])

    try:
        proc = subprocess.run(
            cmd,
            cwd=str(PROJECT_DIR),
            capture_output=True,
            text=True,
            timeout=120,
        )
        output = f"Command: {' '.join(cmd)}\n\n"
        output += proc.stdout
        if proc.stderr:
            output += "\nSTDERR:\n" + proc.stderr
        output += f"\nExit code: {proc.returncode}"
        return output, 200, {"Content-Type": "text/plain; charset=utf-8"}
    except subprocess.TimeoutExpired:
        return "TIMEOUT: Pipeline step took longer than 120 seconds.", 500, {"Content-Type": "text/plain; charset=utf-8"}
    except Exception as exc:
        return f"ERROR: {exc}", 500, {"Content-Type": "text/plain; charset=utf-8"}


@app.route("/api/run-stream/<step>")
def api_run_stream(step: str):
    """Run a pipeline step via Snakemake and stream output in real-time via SSE."""

    step_rules = {
        "scrape": "scrape_species",
        "publish": "publish_observations",
        "kafka": "consume_kafka",
        "audio": "process_audio",
        "report": "generate_report",
        "full": "all",
    }

    if step not in step_rules:
        return jsonify({"error": f"Unknown step: {step}"}), 400

    _unlock_snakemake()

    # Capture args before entering generator (no request context inside it)
    filter_val = request.args.get("filter", "")
    snakefile = str(PROJECT_DIR / "Snakefile")

    def generate():
        cmd = [
            sys.executable, "-m", "snakemake",
            "--snakefile", snakefile,
            "--cores", "1",
        ]
        # Force re-run for individual steps (user explicitly asked for it)
        if step != "full":
            cmd.append("--force")
        # Pass filter through Snakemake's --config for the report step
        if step == "report" and filter_val:
            cmd.extend(["--config", f"filter={filter_val}"])
        cmd.append(step_rules[step])

        yield f"data: {step} started (Snakemake)\n\n"
        try:
            proc = subprocess.Popen(
                cmd,
                cwd=str(PROJECT_DIR),
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                text=True,
                bufsize=1,
            )
            for line in iter(proc.stdout.readline, ""):
                yield f"data: {line.rstrip()}\n\n"
            proc.stdout.close()
            proc.wait()
            yield f"event: done\ndata: {proc.returncode}\n\n"
        except Exception as exc:
            yield f"data: ERROR: {exc}\n\n"

    return Response(
        generate(),
        mimetype="text/event-stream",
        headers={
            "Cache-Control": "no-cache",
            "Connection": "keep-alive",
            "X-Accel-Buffering": "no",
        },
    )


@app.route("/api/logs/<step>")
def api_logs(step: str):
    """Get the latest log for a pipeline step."""
    log_path = PROJECT_DIR / "logs" / f"{step}.log"
    if not log_path.exists():
        return jsonify({"log": f"No log file for {step} yet."})

    lines = log_path.read_text(encoding="utf-8").splitlines()
    return jsonify({"log": "\n".join(lines[-100:])})


@app.route("/api/species/lookup")
def api_species_lookup():
    """Get a single species by taxonomy_id."""
    try:
        config = load_config()
        db = get_mongo_db(config)
        tid = request.args.get("taxonomy_id", "").strip()
        if not tid:
            return jsonify({"error": "Missing taxonomy_id"}), 400
        doc = db[COLL_SPECIES].find_one(
            {"taxonomy_id": tid},
            {"_id": 0, "scientific_name": 1, "common_name": 1, "taxonomy_id": 1,
             "family": 1, "order": 1, "class": 1, "conservation_status": 1},
        )
        if not doc:
            return jsonify(None)
        return jsonify(doc)
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/species/search")
def api_species_search():
    """Quick species search for autocomplete (returns name + taxonomy_id)."""
    try:
        config = load_config()
        db = get_mongo_db(config)
        q = request.args.get("q", "").strip()
        if len(q) < 2:
            return jsonify([])
        regex = {"$regex": q, "$options": "i"}
        cursor = db[COLL_SPECIES].find(
            {"$or": [{"scientific_name": regex}, {"common_name": regex}]},
            {"scientific_name": 1, "common_name": 1, "taxonomy_id": 1, "_id": 0},
        ).limit(10)
        return jsonify([{"sci": d.get("scientific_name",""), "com": d.get("common_name",""), "tid": d.get("taxonomy_id","")} for d in cursor])
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/upload", methods=["POST"])
def api_upload():
    """Upload an audio file, classify it, and return results."""
    if "audio" not in request.files:
        return jsonify({"error": "No audio file provided"}), 400

    file = request.files["audio"]
    if file.filename == "":
        return jsonify({"error": "No file selected"}), 400

    lat = request.form.get("lat", "46.05")
    lng = request.form.get("lng", "14.50")

    # Validate extension
    ext = Path(file.filename).suffix.lower()
    allowed = {".wav", ".mp3", ".flac", ".ogg", ".m4a", ".aac", ".wma"}
    if ext not in allowed:
        return jsonify({"error": f"Unsupported format: {ext}. Allowed: {', '.join(sorted(allowed))}"}), 400

    # Save to data/audio/ as well as a temp location for processing
    filename = secure_filename(file.filename)
    audio_dir = PROJECT_DIR / "data" / "audio"
    audio_dir.mkdir(parents=True, exist_ok=True)
    dest_path = audio_dir / filename
    file.save(str(dest_path))

    # Run process_audio.py on data/audio/ (will skip duplicates by hash)
    cmd = [
        sys.executable, "scripts/process_audio.py",
        "--lat", lat, "--lng", lng,
    ]
    try:
        proc = subprocess.run(
            cmd, cwd=str(PROJECT_DIR), capture_output=True, text=True, timeout=30
        )
        output = proc.stdout + "\n" + proc.stderr
    except subprocess.TimeoutExpired:
        output = "TIMEOUT"

    # Fetch classifications for this file from MongoDB
    try:
        config = load_config()
        db = get_mongo_db(config)
        audio_doc = db[COLL_AUDIO].find_one(
            {"original_filename": filename},
            sort=[("uploaded_at", -1)],
        )
        classifications = []
        if audio_doc:
            classifications = list(
                db[COLL_CLASSIFICATIONS].find(
                    {"audio_file_id": audio_doc["_id"]},
                    {"species_name": 1, "confidence_score": 1, "_id": 0},
                )
            )
    except Exception:
        classifications = []

    return jsonify({
        "filename": filename,
        "classifications": [
            {"name": c["species_name"], "confidence": round(c["confidence_score"] * 100, 1)}
            for c in classifications
        ],
        "output": output.strip()[-500:],
    })


@app.route("/api/observations")
def api_observations():
    """Get Kafka observations from MongoDB with flattened bio fields.
    Accepts optional ?taxonomy_id= and ?search= query parameters."""
    try:
        config = load_config()
        db = get_mongo_db(config)
        tid_filter = request.args.get("taxonomy_id", "").strip()
        search = request.args.get("search", "").strip()

        query = {}
        if tid_filter:
            query["taxonomy_id"] = tid_filter
        if search:
            regex = {"$regex": search, "$options": "i"}
            query["$or"] = [
                {"taxonomy_id": regex},
                {"observer_id": regex},
                {"additional_data.habitat": regex},
                {"additional_data.migration_status": regex},
            ]

        cursor = db[COLL_OBSERVATIONS].find(
            query,
            {
                "taxonomy_id": 1, "location.coordinates": 1,
                "observed_at": 1, "observer_id": 1,
                "additional_data": 1, "consumed_at": 1, "_id": 0,
            },
        ).sort("consumed_at", -1).limit(500)

        obs = []
        bio_field_names = set()
        for o in cursor:
            add = o.get("additional_data", {}) or {}
            coords = o.get("location", {}).get("coordinates", [None, None])

            entry = {
                "taxonomy_id": str(o.get("taxonomy_id") or ""),
                "longitude": coords[0],
                "latitude": coords[1],
                "observed_at": str(o.get("observed_at") or ""),
                "observer_id": str(o.get("observer_id") or ""),
            }

            # Flatten all additional_data fields into the entry
            for k, v in add.items():
                if k in ("habitat", "migration_status"):
                    continue  # already handled below
                entry[k] = v
                bio_field_names.add(k)

            # Explicit bio fields
            entry["habitat"] = str(add.get("habitat") or "")
            entry["migration_status"] = str(add.get("migration_status") or "")
            obs.append(entry)

        return jsonify({
            "observations": obs,
            "bio_fields": sorted(bio_field_names),
        })
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/audio-classifications")
def api_audio_classifications():
    """Get audio files with their classification results."""
    try:
        config = load_config()
        db = get_mongo_db(config)
        audio_cursor = db[COLL_AUDIO].find(
            {},
            {"_id": 1, "original_filename": 1, "uploaded_at": 1, "minio_bucket": 1},
        ).sort("uploaded_at", -1).limit(100)

        audio_list = []
        for a in audio_cursor:
            aid = a["_id"]
            classifications = list(
                db[COLL_CLASSIFICATIONS].find(
                    {"audio_file_id": aid},
                    {"species_name": 1, "confidence_score": 1, "_id": 0},
                )
            )
            audio_list.append({
                "filename": a.get("original_filename", "?"),
                "uploaded_at": str(a.get("uploaded_at") or ""),
                "bucket": a.get("minio_bucket", "bird-audio"),
                "classifications": [
                    {"name": c["species_name"], "confidence": round(c["confidence_score"] * 100, 1)}
                    for c in classifications
                ],
            })
        return jsonify({"audio": audio_list})
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/report")
def api_report():
    """Read the CSV report and return as JSON."""
    try:
        import csv
        import io

        config = load_config()
        csv_path = Path(config["output"]["csv_path"])
        filter_q = (request.args.get("filter") or "").strip().lower()

        if not csv_path.exists():
            return jsonify({"rows": [], "note": "Report not generated yet. Click Generate first."})

        with open(csv_path, encoding="utf-8") as f:
            reader = csv.DictReader(f)
            rows = []
            for row in reader:
                row_clean = {k.strip(): v.strip() for k, v in row.items()}
                name = row_clean.get("species_name", "")
                if filter_q and filter_q not in name.lower():
                    continue
                rows.append({
                    "species_name": name,
                    "sightings": int(row_clean.get("classified_sightings_count", 0)),
                    "avg_confidence": round(float(row_clean.get("avg_confidence", 0)) * 100, 1) if row_clean.get("avg_confidence") else None,
                    "max_confidence": round(float(row_clean.get("max_confidence", 0)) * 100, 1) if row_clean.get("max_confidence") else None,
                })
            return jsonify({"rows": rows})
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/publish-observations", methods=["POST"])
def api_publish_observations():
    """Publish random test observations to the Kafka topic via Snakemake."""
    try:
        _unlock_snakemake()
        snakefile = str(PROJECT_DIR / "Snakefile")
        cmd = [
            sys.executable, "-m", "snakemake",
            "--snakefile", snakefile,
            "--cores", "1",
            "--force",
            "publish_observations",
        ]
        proc = subprocess.run(
            cmd,
            cwd=str(PROJECT_DIR),
            capture_output=True,
            text=True,
            timeout=30,
        )
        output = proc.stdout.strip() if proc.stdout else ""
        if proc.stderr:
            output += "\n" + proc.stderr.strip()
        return jsonify({
            "output": output,
            "exit_code": proc.returncode,
            "success": proc.returncode == 0,
        })
    except subprocess.TimeoutExpired:
        return jsonify({"error": "Timed out publishing to Kafka"}), 500
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


@app.route("/api/reset", methods=["POST"])
def api_reset():
    """Clear all Dionis data from MongoDB and MinIO, delete output flags."""
    from scripts.utils import get_minio_client

    try:
        config = load_config()
        db = get_mongo_db(config)

        # 1. Drop all Dionis MongoDB collections
        dropped = []
        for name in [COLL_SPECIES, COLL_OBSERVATIONS, COLL_AUDIO, COLL_CLASSIFICATIONS]:
            try:
                db[name].drop()
                dropped.append(name)
            except Exception as e:
                return jsonify({"error": f"Failed to drop {name}: {e}"}), 500

        # 2. Clear MinIO buckets
        try:
            mc = get_minio_client(config)
            for bucket in [config["minio"].get("audio_bucket", "bird-audio"),
                           config["minio"].get("logs_bucket", "request-logs")]:
                try:
                    resp = mc.list_objects_v2(Bucket=bucket)
                    for obj in resp.get("Contents", []):
                        mc.delete_object(Bucket=bucket, Key=obj["Key"])
                    # Handle paginated results
                    while resp.get("IsTruncated"):
                        resp = mc.list_objects_v2(
                            Bucket=bucket,
                            ContinuationToken=resp.get("NextContinuationToken"),
                        )
                        for obj in resp.get("Contents", []):
                            mc.delete_object(Bucket=bucket, Key=obj["Key"])
                except Exception:
                    pass  # bucket might not exist
        except Exception as e:
            pass  # MinIO might be down

        # 3. Delete output flag files
        output_dir = Path("output")
        for f in output_dir.glob(".*_done"):
            try:
                f.unlink()
            except Exception:
                pass

        # 4. Remove CSV report
        csv_path = Path(config["output"]["csv_path"])
        if csv_path.exists():
            try:
                csv_path.unlink()
            except Exception:
                pass

        # 5. Remove Snakemake lock + metadata directory
        try:
            import subprocess as sp
            sp.run([sys.executable, "-m", "snakemake", "--snakefile", "Snakefile", "--unlock"],
                   cwd=str(PROJECT_DIR), capture_output=True, timeout=10)
        except Exception:
            pass
        # Also nuke the entire .snakemake metadata folder so Snakemake starts fresh
        snakemake_dir = PROJECT_DIR / ".snakemake"
        if snakemake_dir.exists():
            import shutil
            shutil.rmtree(snakemake_dir, ignore_errors=True)

        return jsonify({
            "dropped_collections": dropped,
            "note": "All data cleared (MongoDB, MinIO, flags, .snakemake metadata). Click 'Run All' to re-run the full pipeline.",
        })
    except Exception as exc:
        return jsonify({"error": str(exc)}), 500


# ═══════════════════════════════════════════════════════════════════════════
#  Helpers
# ═══════════════════════════════════════════════════════════════════════════


def _check_service(name: str, config: dict) -> dict:
    """Quick connectivity check for infrastructure services."""
    try:
        if name == "mongodb":
            db = get_mongo_db(config)
            db.command("ping")
            return {"status": "up"}
        elif name == "minio":
            from utils import get_minio_client

            client = get_minio_client(config)
            client.list_buckets()
            return {"status": "up"}
        elif name == "kafka":
            from confluent_kafka import Consumer

            kafka_cfg = config["kafka"]
            c = Consumer(
                {
                    "bootstrap.servers": kafka_cfg["bootstrap_servers"],
                    "group.id": "dionis-healthcheck",
                    "enable.auto.commit": False,
                }
            )
            c.list_topics(timeout=5)
            c.close()
            return {"status": "up"}
    except Exception as exc:
        return {"status": "down", "error": str(exc)[:100]}


def _unlock_snakemake() -> None:
    """Release any stale Snakemake lock before running a pipeline step."""
    try:
        snakefile = str(PROJECT_DIR / "Snakefile")
        subprocess.run(
            [sys.executable, "-m", "snakemake", "--snakefile", snakefile, "--unlock"],
            cwd=str(PROJECT_DIR),
            capture_output=True,
            timeout=15,
        )
    except Exception:
        pass


# ═══════════════════════════════════════════════════════════════════════════
#  Main
# ═══════════════════════════════════════════════════════════════════════════

if __name__ == "__main__":
    print("\n🦅  Dionis Dashboard → http://localhost:5000\n")
    app.run(host="0.0.0.0", port=5000, debug=True)

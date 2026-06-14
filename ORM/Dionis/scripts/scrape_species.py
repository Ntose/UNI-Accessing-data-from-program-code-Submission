"""
Dionis — Step 1: Bird Species Scraper
======================================
Fetches bird species data from https://aves.regoch.net/aves.json (GBIF-sourced)
and stores it in the MongoDB 'bird_species' collection.

The aves.json file contains ~1000 bird species with full GBIF taxonomy data:
scientific name, canonical name, rank, family, order, class, phylum, kingdom,
genus, vernacular names (common names in many languages), conservation status,
habitat descriptions, and more.

Idempotent: if the collection already contains documents and
*skip_if_exists* is True (default), the script exits without re-scraping.

Usage:
    python scripts/scrape_species.py [--config config.yaml] [--force]
"""

import argparse
import logging
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

import requests
from requests.adapters import HTTPAdapter
from urllib3.util.retry import Retry

# Allow running this script directly from the project root
sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import (  # noqa: E402
    COLL_SPECIES,
    get_mongo_db,
    load_config,
    setup_logging,
)

logger = logging.getLogger(__name__)


# ── HTTP session with retry logic ──────────────────────────────────────────
def _build_session(max_retries: int = 3, timeout: int = 30) -> requests.Session:
    """Create a requests.Session with exponential-backoff retry."""
    session = requests.Session()
    retry_strategy = Retry(
        total=max_retries,
        backoff_factor=1.0,
        status_forcelist=[429, 500, 502, 503, 504],
        allowed_methods=["GET"],
    )
    adapter = HTTPAdapter(max_retries=retry_strategy)
    session.mount("https://", adapter)
    session.mount("http://", adapter)
    session.timeout = timeout
    return session


def _fetch_json(
    session: requests.Session, url: str, *, timeout: int = 30
) -> Optional[Any]:
    """GET *url* and return parsed JSON, or None on failure."""
    try:
        resp = session.get(url, timeout=timeout)
        resp.raise_for_status()
        return resp.json()
    except requests.exceptions.RequestException as exc:
        logger.error("HTTP request failed for %s: %s", url, exc)
        return None


# ── Data normalization ─────────────────────────────────────────────────────

def _extract_common_name(vernacular_names: List[Dict[str, str]]) -> Optional[str]:
    """Extract the English common name from GBIF vernacularNames list."""
    if not vernacular_names:
        return None
    # Prefer English
    for vn in vernacular_names:
        if isinstance(vn, dict) and vn.get("language") == "eng":
            return vn.get("vernacularName", "").strip()
    # Fallback: first available
    first = vernacular_names[0]
    if isinstance(first, dict):
        return first.get("vernacularName", "").strip()
    return None


def _normalize_species(raw: Dict[str, Any]) -> Dict[str, Any]:
    """Normalise a GBIF species entry into the canonical MongoDB document.

    The aves.json entries from GBIF contain fields like:
        key, scientificName, canonicalName, rank, taxonomicStatus,
        kingdom, phylum, class, order, family, genus, species,
        vernacularNames, threatStatuses, descriptions, habitats, ...
    """
    # ── Taxonomy ID ───────────────────────────────────────────────────
    taxonomy_id = str(raw.get("key") or raw.get("taxonID", "")).strip()

    # ── Names ─────────────────────────────────────────────────────────
    scientific_name = (raw.get("scientificName") or raw.get("canonicalName", "")).strip()
    canonical_name = (raw.get("canonicalName") or "").strip()
    common_name = _extract_common_name(raw.get("vernacularNames", []))

    # ── Classification ────────────────────────────────────────────────
    family = raw.get("family", "").strip() or None
    order = raw.get("order", "").strip() or None
    class_name = raw.get("class", "").strip() or None
    phylum = raw.get("phylum", "").strip() or None
    kingdom = raw.get("kingdom", "").strip() or None
    genus = raw.get("genus", "").strip() or None
    rank = raw.get("rank", "").strip() or None

    # ── Conservation ──────────────────────────────────────────────────
    threat_statuses = raw.get("threatStatuses", [])
    conservation_status = threat_statuses[0] if threat_statuses else None

    # ── Additional metadata ───────────────────────────────────────────
    additional: Dict[str, Any] = {}

    # Store all vernacular names for reference
    if raw.get("vernacularNames"):
        additional["vernacular_names"] = raw["vernacularNames"]

    # Store habitat descriptions
    if raw.get("descriptions"):
        additional["descriptions"] = [
            d["description"] for d in raw["descriptions"]
            if isinstance(d, dict) and "description" in d
        ]

    # Store taxonomic status
    if raw.get("taxonomicStatus"):
        additional["taxonomic_status"] = raw["taxonomicStatus"]

    # Store extinction status
    additional["extinct"] = raw.get("extinct", False)

    # Store habitats if present
    if raw.get("habitats"):
        additional["habitats"] = raw["habitats"]

    doc: Dict[str, Any] = {
        "taxonomy_id": taxonomy_id,
        "scientific_name": scientific_name,
        "canonical_name": canonical_name,
        "common_name": common_name,
        "rank": rank,
        "family": family,
        "order": order,
        "class": class_name,
        "phylum": phylum,
        "kingdom": kingdom,
        "genus": genus,
        "conservation_status": conservation_status,
        "additional_metadata": additional,
        "scraped_at": datetime.now(timezone.utc),
    }

    return doc


# ── Main scraping routine ──────────────────────────────────────────────────

def scrape_species(config: Dict[str, Any], force: bool = False) -> Dict[str, int]:
    """Main scraping routine.

    Fetches aves.json from the configured base_url, normalizes each entry,
    and upserts into MongoDB.

    Args:
        config: Loaded configuration dictionary.
        force: If True, re-scrape even when the collection already has data.

    Returns:
        Dict with counts: {'inserted': int, 'updated': int, 'skipped': int}.
    """
    logger = setup_logging("scrape_species", config=config)
    db = get_mongo_db(config)
    collection = db[COLL_SPECIES]

    # ── Idempotency check ──────────────────────────────────────────────
    existing_count = collection.count_documents({})
    if existing_count > 0 and not force and config["scraping"].get("skip_if_exists", True):
        logger.info(
            "Collection '%s' already contains %d documents. Skipping (use --force to re-scrape).",
            COLL_SPECIES,
            existing_count,
        )
        Path("output/.scrape_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.scrape_done").touch()
        return {"inserted": 0, "updated": 0, "skipped": existing_count}

    if force and existing_count > 0:
        logger.info(
            "Force flag set — re-scraping species. %d existing documents will be upserted.",
            existing_count,
        )

    # ── Ensure unique index ────────────────────────────────────────────
    collection.create_index("taxonomy_id", unique=True, background=True)
    # Also index common fields for queries
    collection.create_index("scientific_name", background=True)
    collection.create_index("common_name", background=True)
    collection.create_index("family", background=True)
    collection.create_index("order", background=True)

    # ── Fetch species data from aves.json ──────────────────────────────
    base_url: str = config["scraping"]["base_url"].rstrip("/")
    url = f"{base_url}/aves.json"

    logger.info("Fetching species data from %s ...", url)
    session = _build_session()
    data = _fetch_json(session, url)

    if data is None:
        logger.error("Failed to retrieve species data from %s. Aborting.", url)
        Path("output/.scrape_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.scrape_done").touch()
        return {"inserted": 0, "updated": 0, "skipped": 0}

    # data should be a list of species objects
    if isinstance(data, dict):
        # Try common envelope patterns
        for key in ("species", "data", "results", "items"):
            if key in data:
                data = data[key]
                break
        else:
            logger.error("Unexpected JSON structure (not a list). Keys: %s", list(data.keys()))
            Path("output/.scrape_done").parent.mkdir(parents=True, exist_ok=True)
            Path("output/.scrape_done").touch()
            return {"inserted": 0, "updated": 0, "skipped": 0}

    if not isinstance(data, list):
        logger.error("Expected a list of species, got %s.", type(data).__name__)
        Path("output/.scrape_done").parent.mkdir(parents=True, exist_ok=True)
        Path("output/.scrape_done").touch()
        return {"inserted": 0, "updated": 0, "skipped": 0}

    species_list: List[Dict[str, Any]] = data
    logger.info("Retrieved %d species records.", len(species_list))

    # ── Upsert each species ────────────────────────────────────────────
    inserted = 0
    updated = 0
    skipped_missing_id = 0

    for idx, raw in enumerate(species_list, start=1):
        if not isinstance(raw, dict):
            continue

        doc = _normalize_species(raw)
        taxonomy_id = doc.get("taxonomy_id")

        if not taxonomy_id:
            logger.warning("Skipping record %d — missing taxonomy_id (GBIF key).", idx)
            skipped_missing_id += 1
            continue

        try:
            result = collection.update_one(
                {"taxonomy_id": taxonomy_id},
                {"$set": doc},
                upsert=True,
            )
            if result.upserted_id is not None:
                inserted += 1
            elif result.modified_count > 0:
                updated += 1
        except Exception as exc:
            logger.error("Error upserting taxonomy_id='%s': %s", taxonomy_id, exc)

        if idx % 100 == 0:
            logger.info("  … processed %d/%d species …", idx, len(species_list))


    logger.info(
        "Species scraping complete: %d inserted, %d updated, %d skipped (no ID), %d total processed.",
        inserted,
        updated,
        skipped_missing_id,
        len(species_list),
    )
    Path("output/.scrape_done").parent.mkdir(parents=True, exist_ok=True)
    Path("output/.scrape_done").touch()
    return {"inserted": inserted, "updated": updated, "skipped": skipped_missing_id}


# ── CLI entry point ────────────────────────────────────────────────────────
def main() -> None:
    parser = argparse.ArgumentParser(
        description="Step 1 — Scrape bird species from aves.regoch.net → MongoDB",
    )
    parser.add_argument(
        "--config",
        default="config.yaml",
        help="Path to YAML configuration file (default: config.yaml)",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Force re-scrape even if the species collection already has data.",
    )
    args = parser.parse_args()

    config = load_config(args.config)
    scrape_species(config, force=args.force)


if __name__ == "__main__":
    main()

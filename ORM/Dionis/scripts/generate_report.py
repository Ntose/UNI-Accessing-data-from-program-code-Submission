"""
Dionis — Step 4: Generate CSV Statistics Report
=================================================
Queries MongoDB for classification results, joins with species and observations,
applies data cleaning/transformations, supports fuzzy species name filtering,
and outputs a CSV report.

LO3 Desired (5 points): Fuzzy filtering + data cleaning + CSV generation.

Usage:
    python scripts/generate_report.py
    python scripts/generate_report.py --filter "sparrow"
    python scripts/generate_report.py --filter "eagle" --config config.yaml
"""

import argparse
import logging
import os
import sys
from collections import defaultdict
from datetime import datetime
from pathlib import Path
from typing import Any, Dict, List, Optional, Set, Tuple

import pandas as pd
from thefuzz import process as fuzz_process

# Ensure the scripts/ directory is on sys.path so we can import utils
_SCRIPT_DIR = Path(__file__).resolve().parent
if str(_SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(_SCRIPT_DIR))

from utils import (  # noqa: E402
    COLL_AUDIO,
    COLL_CLASSIFICATIONS,
    COLL_OBSERVATIONS,
    COLL_SPECIES,
    get_mongo_db,
    load_config,
    setup_logging,
)

logger = logging.getLogger("generate_report")

# ── Constants ──────────────────────────────────────────────────────────────
_REQUIRED_CSV_COLUMNS: List[str] = [
    "species_name",
    "classified_sightings_count",
    "avg_confidence",
    "max_confidence",
    "unique_locations",
]

# Fields we attempt to aggregate from observations (numeric averages)
_OBSERVATION_NUMERIC_FIELDS: Set[str] = {
    "body_size",
    "body_temperature",
    "weight",
    "wingspan",
    "heart_rate",
}

# Fields we collect as a comma-separated list
_OBSERVATION_CATEGORICAL_FIELDS: Set[str] = {
    "migration_status",
    "flight_pattern",
    "habitat",
    "plumage",
    "diet",
    "behavior",
}


# ═══════════════════════════════════════════════════════════════════════════
#  Data Loading
# ═══════════════════════════════════════════════════════════════════════════

def load_classifications(db, min_confidence: float) -> pd.DataFrame:
    """
    Load classification results with confidence >= min_confidence.
    Returns DataFrame with columns: _id, audio_file_id, species_name, confidence_score, ...
    """
    coll = db[COLL_CLASSIFICATIONS]
    cursor = coll.find(
        {"confidence_score": {"$gte": min_confidence}},
        {"_id": 1, "audio_file_id": 1, "species_name": 1, "confidence_score": 1},
    )
    df = pd.DataFrame(list(cursor))
    logger.info("Loaded %d classification records (confidence >= %.2f)", len(df), min_confidence)
    return df


def load_species(db) -> pd.DataFrame:
    """
    Load bird species from MongoDB.
    Returns DataFrame with columns: _id, taxonomy_code, scientific_name, common_name, family, order, genus, ...
    """
    coll = db[COLL_SPECIES]
    cursor = coll.find({}, {"_id": 1, "taxonomy_id": 1, "scientific_name": 1, "common_name": 1,
                             "family": 1, "order": 1, "genus": 1})
    df = pd.DataFrame(list(cursor))
    logger.info("Loaded %d bird species records", len(df))
    return df


def load_audio_files(db) -> pd.DataFrame:
    """
    Load audio file metadata from MongoDB.
    Returns DataFrame with columns: _id, original_filename, associated_location, ...
    """
    coll = db[COLL_AUDIO]
    cursor = coll.find({}, {"_id": 1, "original_filename": 1, "associated_location": 1})
    df = pd.DataFrame(list(cursor))
    logger.info("Loaded %d audio file records", len(df))
    return df


def load_observations(db) -> pd.DataFrame:
    """
    Load all field observations from MongoDB.
    Returns DataFrame with dynamic columns (different observations may have different fields).
    """
    coll = db[COLL_OBSERVATIONS]
    cursor = coll.find({})
    df = pd.DataFrame(list(cursor))
    logger.info("Loaded %d observation records", len(df))
    return df


# ═══════════════════════════════════════════════════════════════════════════
#  Data Cleaning & Transformation
# ═══════════════════════════════════════════════════════════════════════════

def clean_classifications(df: pd.DataFrame) -> pd.DataFrame:
    """
    Clean classification data:
    - Drop rows missing species_name or audio_file_id
    - Normalize species_name (strip, title case)
    - Deduplicate: keep highest confidence_score per (audio_file_id, species_name)
    """
    initial = len(df)

    # Drop rows with null species_name or audio_file_id
    df = df.dropna(subset=["species_name", "audio_file_id"])

    # Normalize species names
    df["species_name"] = (
        df["species_name"]
        .astype(str)
        .str.strip()
        .str.title()
    )

    # Deduplicate: per audio_file + species, keep highest confidence
    df = df.sort_values("confidence_score", ascending=False)
    df = df.drop_duplicates(subset=["audio_file_id", "species_name"], keep="first")

    removed = initial - len(df)
    logger.info("Cleaned classifications: removed %d rows (%d remaining)", removed, len(df))
    return df


def clean_species(df: pd.DataFrame) -> pd.DataFrame:
    """
    Clean species data:
    - Normalize scientific_name and common_name
    - Fill missing values with sensible defaults
    """
    if "scientific_name" in df.columns:
        df["scientific_name"] = df["scientific_name"].astype(str).str.strip()
    if "common_name" in df.columns:
        df["common_name"] = df["common_name"].astype(str).str.strip().str.title()

    for col in ["family", "order", "genus"]:
        if col in df.columns:
            df[col] = df[col].fillna("Unknown").astype(str).str.strip()

    return df


def clean_observations(df: pd.DataFrame) -> pd.DataFrame:
    """
    Clean observation data:
    - Validate coordinates (lat in [-90, 90], lng in [-180, 180])
    - Convert date/timestamp fields to ISO strings
    - Fill missing categorical fields with 'unknown'
    """
    if df.empty:
        return df

    # Validate coordinates
    if "latitude" in df.columns:
        df["latitude"] = pd.to_numeric(df["latitude"], errors="coerce")
        df = df[(df["latitude"] >= -90) & (df["latitude"] <= 90)]
    if "longitude" in df.columns:
        df["longitude"] = pd.to_numeric(df["longitude"], errors="coerce")
        df = df[(df["longitude"] >= -180) & (df["longitude"] <= 180)]

    # Convert timestamp fields
    for ts_col in ["timestamp", "observed_at", "created_at"]:
        if ts_col in df.columns:
            df[ts_col] = pd.to_datetime(df[ts_col], errors="coerce").astype(str)

    # Fill categoricals
    for col in _OBSERVATION_CATEGORICAL_FIELDS:
        if col in df.columns:
            df[col] = df[col].fillna("unknown").astype(str).str.strip().str.lower()

    # Fill numerics with NaN (will be handled in aggregation)
    for col in _OBSERVATION_NUMERIC_FIELDS:
        if col in df.columns:
            df[col] = pd.to_numeric(df[col], errors="coerce")

    logger.info("Cleaned observations: %d rows remaining", len(df))
    return df


# ═══════════════════════════════════════════════════════════════════════════
#  Joining
# ═══════════════════════════════════════════════════════════════════════════

def join_data(
    classifications: pd.DataFrame,
    species: pd.DataFrame,
    audio_files: pd.DataFrame,
) -> pd.DataFrame:
    """
    Join classifications with species (on species_name ↔ scientific_name or common_name)
    and audio_files (on audio_file_id).

    Returns a merged DataFrame with all relevant columns.
    """
    # Try matching by scientific_name first, then common_name
    # Since classifications contain species_name from the API, we need to
    # match against both scientific_name and common_name in the species collection.

    # Approach: create a lookup mapping for species names
    species_lookup_sci: Dict[str, Dict] = {}
    species_lookup_common: Dict[str, Dict] = {}

    for _, row in species.iterrows():
        sci = str(row.get("scientific_name", "")).strip().lower()
        common = str(row.get("common_name", "")).strip().lower()
        row_dict = row.to_dict()
        if sci:
            species_lookup_sci[sci] = row_dict
        if common:
            species_lookup_common[common] = row_dict

    # Match each classification to species
    matched_species: List[Optional[Dict]] = []
    for _, row in classifications.iterrows():
        name = str(row["species_name"]).strip().lower()
        match = species_lookup_sci.get(name) or species_lookup_common.get(name)
        matched_species.append(match)

    # Build a species lookup DataFrame
    species_matched_df = pd.DataFrame([m if m is not None else {} for m in matched_species])
    # Add species info columns
    for col in ["scientific_name", "common_name", "family", "order", "genus", "taxonomy_id"]:
        if col in species_matched_df.columns:
            classifications[col] = species_matched_df[col].values if len(species_matched_df) > 0 else None

    # Join with audio_files for location info
    if not audio_files.empty and "associated_location" in audio_files.columns:
        # Extract lat/lng from associated_location if it's a dict
        audio_lookup: Dict[Any, Dict] = {}
        for _, row in audio_files.iterrows():
            aid = row["_id"]
            audio_lookup[aid] = row.to_dict()

        def _get_location(aid):
            info = audio_lookup.get(aid, {})
            loc = info.get("associated_location", {})
            if isinstance(loc, dict):
                return pd.Series({
                    "location_lat": loc.get("latitude"),
                    "location_lng": loc.get("longitude"),
                })
            return pd.Series({"location_lat": None, "location_lng": None})

        loc_df = classifications["audio_file_id"].apply(_get_location)
        classifications = pd.concat([classifications, loc_df], axis=1)

    logger.info("Joined data: %d rows after merge", len(classifications))
    return classifications


def attach_observations(
    joined: pd.DataFrame,
    observations: pd.DataFrame,
) -> pd.DataFrame:
    """
    Attach relevant observational data to each species by matching
    on species taxonomy_code and proximity (simple approach: assign all
    observations to the species they reference, then aggregate later).
    """
    if observations.empty:
        return joined

    # If observations have a taxonomy_code or species_name, group by it
    obs_group_col = None
    for col in ["taxonomy_id", "species_taxonomy_id", "species_name"]:
        if col in observations.columns:
            obs_group_col = col
            break

    if obs_group_col is None:
        logger.warning("No species identifier found in observations; cannot attach observation data")
        return joined

    # We'll store a reference — the actual aggregation happens later
    # For now, mark which observation columns are available
    available_obs_cols = [c for c in observations.columns
                          if c not in ("_id", "timestamp", "observed_at", "created_at",
                                        "latitude", "longitude")]
    joined.attrs["observation_columns"] = available_obs_cols
    joined.attrs["observations_df"] = observations
    joined.attrs["obs_group_col"] = obs_group_col

    logger.info("Observations attached: %d columns available for aggregation", len(available_obs_cols))
    return joined


# ═══════════════════════════════════════════════════════════════════════════
#  Fuzzy Filtering
# ═══════════════════════════════════════════════════════════════════════════

def apply_fuzzy_filter(
    df: pd.DataFrame,
    filter_query: str,
    threshold: int = 80,
) -> pd.DataFrame:
    """
    Filter the DataFrame to only include species whose names fuzzy-match
    the filter query above the given threshold (0-100).

    Matches against scientific_name, common_name, and species_name columns.
    Uses thefuzz (rapidfuzz wrapper) for fuzzy string matching.
    """
    if not filter_query or df.empty:
        return df

    # Collect all unique species names from the DataFrame
    names_to_check: Set[str] = set()
    for col in ["species_name", "scientific_name", "common_name"]:
        if col in df.columns:
            names_to_check.update(df[col].dropna().astype(str).str.strip().str.lower())

    if not names_to_check:
        logger.warning("No species names found for fuzzy filtering")
        return df

    # Use thefuzz to find matches above threshold
    # extractBests returns list of (match, score) tuples
    best_matches = fuzz_process.extractBests(
        filter_query.lower(),
        list(names_to_check),
        score_cutoff=threshold,
        limit=None,  # return all matches above threshold
    )

    matched_names = {match[0].lower() for match in best_matches}
    logger.info(
        "Fuzzy filter '%s' matched %d species names (threshold=%d): %s",
        filter_query,
        len(matched_names),
        threshold,
        ", ".join(sorted(matched_names)[:20]),
    )

    if not matched_names:
        logger.warning("No species matched the fuzzy filter '%s'", filter_query)
        return df.iloc[0:0]  # return empty DataFrame with same schema

    # Filter rows where any of the name columns match
    mask = pd.Series(False, index=df.index)
    for col in ["species_name", "scientific_name", "common_name"]:
        if col in df.columns:
            mask |= df[col].astype(str).str.strip().str.lower().isin(matched_names)

    filtered = df[mask].copy()
    logger.info("Fuzzy filter reduced rows from %d to %d", len(df), len(filtered))
    return filtered


# ═══════════════════════════════════════════════════════════════════════════
#  Aggregation
# ═══════════════════════════════════════════════════════════════════════════

def aggregate_statistics(df: pd.DataFrame) -> pd.DataFrame:
    """
    Aggregate per-species statistics from the joined classification data.

    Produces columns:
        species_name, classified_sightings_count, avg_confidence,
        max_confidence, unique_locations, [dynamic observation columns...]
    """
    if df.empty:
        return pd.DataFrame(columns=_REQUIRED_CSV_COLUMNS)

    # Determine the primary species name column
    species_col = "species_name"
    if species_col not in df.columns:
        # Fall back to common_name or scientific_name
        for alt in ["common_name", "scientific_name"]:
            if alt in df.columns:
                species_col = alt
                break

    # Aggregate confidence scores
    agg: Dict[str, Any] = {
        "classified_sightings_count": pd.NamedAgg(column=species_col, aggfunc="count"),
    }

    if "confidence_score" in df.columns:
        agg["avg_confidence"] = pd.NamedAgg(column="confidence_score", aggfunc="mean")
        agg["max_confidence"] = pd.NamedAgg(column="confidence_score", aggfunc="max")

    # Count unique locations
    if "location_lat" in df.columns and "location_lng" in df.columns:
        # Create a combined location string for unique counting
        df["_location_key"] = (
            df["location_lat"].astype(str).fillna("") + "|" +
            df["location_lng"].astype(str).fillna("")
        )
        agg["unique_locations"] = pd.NamedAgg(column="_location_key", aggfunc=lambda x: x.nunique())

    # Also include other species info columns (first value per group)
    for col in ["scientific_name", "common_name", "family", "order", "genus", "taxonomy_id"]:
        if col in df.columns and col != species_col:
            agg[col] = pd.NamedAgg(column=col, aggfunc="first")

    grouped = df.groupby(species_col, dropna=True).agg(**agg).reset_index()

    # Rename the group column to species_name for consistency
    if species_col != "species_name":
        grouped = grouped.rename(columns={species_col: "species_name"})

    # Round numeric columns
    for col in ["avg_confidence", "max_confidence"]:
        if col in grouped.columns:
            grouped[col] = grouped[col].round(4)

    # Attach observation aggregations if available
    observations_df = df.attrs.get("observations_df")
    obs_group_col = df.attrs.get("obs_group_col")

    if observations_df is not None and obs_group_col is not None and not observations_df.empty:
        grouped = _aggregate_observations(grouped, observations_df, obs_group_col)

    # Sort by count descending
    grouped = grouped.sort_values("classified_sightings_count", ascending=False).reset_index(drop=True)

    logger.info("Aggregated %d species with statistics", len(grouped))
    return grouped


def _aggregate_observations(
    grouped: pd.DataFrame,
    observations: pd.DataFrame,
    obs_group_col: str,
) -> pd.DataFrame:
    """
    Aggregate observational data per species and merge into the grouped DataFrame.
    """
    obs_agg: Dict[str, Any] = {}

    # Normalize the group column in observations
    obs_df = observations.copy()
    if obs_group_col in obs_df.columns:
        obs_df[obs_group_col] = obs_df[obs_group_col].astype(str).str.strip().str.lower()

    # Aggregate numeric fields (mean)
    for field in _OBSERVATION_NUMERIC_FIELDS:
        if field in obs_df.columns:
            obs_agg[f"obs_avg_{field}"] = pd.NamedAgg(column=field, aggfunc="mean")
            obs_agg[f"obs_count_{field}"] = pd.NamedAgg(column=field, aggfunc="count")

    # Aggregate categorical fields (most common value)
    for field in _OBSERVATION_CATEGORICAL_FIELDS:
        if field in obs_df.columns:
            obs_agg[f"obs_{field}"] = pd.NamedAgg(
                column=field,
                aggfunc=lambda x: x.mode().iloc[0] if not x.mode().empty else "unknown",
            )

    if not obs_agg:
        return grouped

    obs_grouped = obs_df.groupby(obs_group_col, dropna=True).agg(**obs_agg).reset_index()
    obs_grouped = obs_grouped.rename(columns={obs_group_col: "species_name"})

    # Normalize species_name in grouped for matching
    grouped["_match_key"] = grouped["species_name"].astype(str).str.strip().str.lower()
    obs_grouped["_match_key"] = obs_grouped["species_name"].astype(str).str.strip().str.lower()

    # Merge
    grouped = grouped.merge(
        obs_grouped.drop(columns=["species_name"]),
        on="_match_key",
        how="left",
        suffixes=("", "_obs"),
    )
    grouped = grouped.drop(columns=["_match_key"])

    # Round observation numeric columns
    for col in grouped.columns:
        if col.startswith("obs_avg_"):
            grouped[col] = grouped[col].round(4)

    return grouped


# ═══════════════════════════════════════════════════════════════════════════
#  CSV Output
# ═══════════════════════════════════════════════════════════════════════════

def write_csv(df: pd.DataFrame, output_path: str) -> str:
    """
    Write the final report DataFrame to CSV.
    Creates parent directories if needed.
    Returns the resolved output path.
    """
    out = Path(output_path).resolve()
    out.parent.mkdir(parents=True, exist_ok=True)

    # Remove internal/helper columns before writing
    cols_to_drop = [c for c in df.columns if c.startswith("_")]
    df = df.drop(columns=cols_to_drop, errors="ignore")

    # Determine column order: required columns first, then the rest alphabetically
    required_present = [c for c in _REQUIRED_CSV_COLUMNS if c in df.columns]
    other_cols = sorted(c for c in df.columns if c not in _REQUIRED_CSV_COLUMNS)
    df = df[required_present + other_cols]

    df.to_csv(out, index=False, encoding="utf-8")
    logger.info("CSV report written to: %s (%d rows, %d columns)", out, len(df), len(df.columns))
    return str(out)


# ═══════════════════════════════════════════════════════════════════════════
#  Main Entry Point
# ═══════════════════════════════════════════════════════════════════════════

def generate_report(
    filter_query: Optional[str] = None,
    config_path: str = "config.yaml",
) -> str:
    """
    Run the full report generation pipeline.

    Args:
        filter_query: Optional fuzzy species name filter.
        config_path: Path to the YAML configuration file.

    Returns:
        Path to the generated CSV file.
    """
    config = load_config(config_path)
    setup_logging(config=config)

    logger.info("=" * 60)
    logger.info("Dionis — Report Generation Started")
    logger.info("=" * 60)

    # ── Connect ────────────────────────────────────────────────────────
    db = get_mongo_db(config)
    min_confidence = config.get("output", {}).get("min_confidence", 0.5)
    fuzzy_threshold = config.get("output", {}).get("fuzzy_threshold", 80)
    csv_path = config.get("output", {}).get("csv_path", "./output/bird_statistics.csv")

    # ── Load ───────────────────────────────────────────────────────────
    classifications = load_classifications(db, min_confidence)
    if classifications.empty:
        logger.warning("No classifications found at or above confidence %.2f — generating empty report", min_confidence)
        empty_df = pd.DataFrame(columns=_REQUIRED_CSV_COLUMNS)
        return write_csv(empty_df, csv_path)

    species = load_species(db)
    audio_files = load_audio_files(db)
    observations = load_observations(db)

    # ── Clean ──────────────────────────────────────────────────────────
    classifications = clean_classifications(classifications)
    species = clean_species(species)
    observations = clean_observations(observations)

    # ── Join ───────────────────────────────────────────────────────────
    joined = join_data(classifications, species, audio_files)
    joined = attach_observations(joined, observations)

    # ── Fuzzy filter (optional) ────────────────────────────────────────
    if filter_query:
        joined = apply_fuzzy_filter(joined, filter_query, threshold=fuzzy_threshold)
        if joined.empty:
            logger.warning("Fuzzy filter '%s' matched no species — generating empty report", filter_query)
            empty_df = pd.DataFrame(columns=_REQUIRED_CSV_COLUMNS)
            return write_csv(empty_df, csv_path)

    # ── Aggregate ──────────────────────────────────────────────────────
    report_df = aggregate_statistics(joined)

    # ── Write CSV ──────────────────────────────────────────────────────
    result_path = write_csv(report_df, csv_path)

    # ── Summary ────────────────────────────────────────────────────────
    logger.info("=" * 60)
    logger.info("Report Summary:")
    logger.info("  Total species in report: %d", len(report_df))
    logger.info("  Total classified sightings: %d",
                report_df["classified_sightings_count"].sum() if not report_df.empty else 0)
    if not report_df.empty:
        logger.info("  Top species: %s (%d sightings)",
                    report_df.iloc[0].get("species_name", "N/A"),
                    report_df.iloc[0].get("classified_sightings_count", 0))
    if filter_query:
        logger.info("  Fuzzy filter applied: '%s' (threshold=%d)", filter_query, fuzzy_threshold)
    logger.info("  Output: %s", result_path)
    logger.info("=" * 60)

    return result_path


def main() -> None:
    """CLI entry point."""
    parser = argparse.ArgumentParser(
        description="Dionis — Generate CSV statistics report for bird sightings",
    )
    parser.add_argument(
        "--filter", "-f",
        type=str,
        default=None,
        help="Fuzzy species name filter (e.g., 'sparrow', 'eagle')",
    )
    parser.add_argument(
        "--config", "-c",
        type=str,
        default="config.yaml",
        help="Path to configuration YAML file (default: config.yaml)",
    )
    parser.add_argument(
        "--output", "-o",
        type=str,
        default=None,
        help="Override output CSV path from config",
    )
    args = parser.parse_args()

    # If --output is specified, inject into config before loading
    if args.output:
        os.environ["OUTPUT_CSV_PATH"] = args.output

    result = generate_report(
        filter_query=args.filter,
        config_path=args.config,
    )
    print(f"\n--- Report generated: {result}")


if __name__ == "__main__":
    main()

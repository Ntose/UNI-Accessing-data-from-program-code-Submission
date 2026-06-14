# Dionis — Bird Sightings Data Pipeline

## Project Overview

Dionis is a 4-step data processing pipeline that generates a CSV dataset of bird sightings. It combines bird species taxonomy data, field observations from Kafka, and audio file classification to produce a comprehensive statistics report.

**Technologies:** Python, MongoDB, MinIO (S3), Kafka, Snakemake, Flask  
**Architecture:** Microservice-oriented pipeline orchestrated via Snakemake  

---

## Architecture

```
aves.regoch.net/aves.json  ── Step 1 (Scrape) ──> MongoDB: bird_species (1000 species)
                                                          
Kafka: bird-observations  ── Step 2 (Consume) ──> MongoDB: observations          

data/audio/*.wav           ── Step 3 (Process) ──> MinIO: bird-audio bucket     
                               + API classify    ──> MongoDB: classification_results

MongoDB collections        ── Step 4 (Report)  ──> output/bird_statistics.csv
```

---

## Step-by-Step Functionality

### Step 1: Scrape Species (`scrape_species.py`)

- **Source:** `https://aves.regoch.net/aves.json` (GBIF-sourced data, 1000 bird species)
- **Destination:** MongoDB `dionis.bird_species` collection
- **Key features:**
  - Fetches full JSON dataset from aves.json
  - Extracts: taxonomy_id (GBIF key), scientific name, canonical name, English common name, family, order, class, phylum, kingdom, genus, rank, conservation status, vernacular names (30+ languages), habitat descriptions
  - Idempotent: skips if collection already populated (`--force` to override)
  - Upserts by taxonomy_id to avoid duplicates
  - Creates indexes on: taxonomy_id (unique), scientific_name, common_name, family, order

### Step 2: Consume Kafka (`consume_kafka.py`)

- **Source:** Kafka topic `bird-observations` on `localhost:9092`
- **Destination:** MongoDB `dionis.observations` collection
- **Key features:**
  - Connects as consumer group `dionis-consumer`
  - Validates required fields: taxonomy_id, longitude, latitude
  - Returns `consumed`, `skipped`, `errors` counts
  - Variable biological data stored in flexible `additional_data` sub-document
  - Handles empty topics (30-second timeout)
  - GeoJSON Point format for locations (enables geospatial queries)

### Step 3: Process Audio (`process_audio.py`)

- **Source:** `data/audio/` directory (supports .wav, .mp3, .flac, .ogg, .m4a, .aac, .wma)
- **Destinations:**
  - MinIO `bird-audio` bucket (audio files + request logs)
  - MongoDB `audio_files` collection (metadata)
  - MongoDB `classification_results` collection (API results)
- **Key features:**
  - SHA-256 content deduplication (skips already-uploaded files)
  - Uploads to MinIO with date-prefixed object keys (e.g. `2026-06-12/abc123_file.wav`)
  - Sends each file to `https://aves.regoch.net/api/classify` for bird identification
  - Stores classification results with species name and confidence score
  - Request logs stored in MinIO `request-logs` bucket
  - Each file associated with GPS coordinates (CLI `--lat`/`--lng` or config defaults)
  - Supports `--source-dir` to override the audio directory

### Step 4: Generate Report (`generate_report.py`)

- **Source:** MongoDB collections (bird_species, observations, audio_files, classification_results)
- **Destination:** `output/bird_statistics.csv`
- **Key features:**
  - Loads classifications with confidence >= threshold
  - Joins with species data by matching species_name to scientific_name/common_name
  - Data cleaning: deduplication, name normalization (strip, title case), null handling
  - Coordinate validation (lat [-90,90], lng [-180,180])
  - Aggregation: per-species sightings count, average confidence, max confidence
  - Optional fuzzy filter via `--filter` (uses thefuzz library, threshold 80)
  - CSV columns: species_name, classified_sightings_count, avg_confidence, max_confidence

---

## Infrastructure

### Docker Services (docker-compose.yml)

| Service | Image | Port | Purpose |
|---------|-------|------|---------|
| MinIO | minio/minio:latest | 9000 (API), 9001 (Console) | S3-compatible audio file storage |
| Kafka | confluentinc/cp-kafka:7.6.0 | 9092 | Message broker for bird observations |

**External (not in compose):** MongoDB on `localhost:27017` (user: ntose)

### Configuration (`config.yaml`)

All values can be overridden with environment variables. Key sections:
- `mongodb`: Connection URI and database name
- `minio`: Endpoint, credentials, bucket names
- `kafka`: Broker, topic, consumer settings
- `scraping`: Source URL, skip/force behavior
- `classification`: API URL, timeout, retry policy
- `audio`: Source directory, supported formats, GPS defaults
- `output`: CSV path, fuzzy threshold, confidence minimum

---

## Running the Pipeline

### Quick Start
```bash
py scripts/main.py                          # Full pipeline
py scripts/main.py --step scrape            # Single step
py scripts/main.py --filter "sparrow"       # With fuzzy filter
py scripts/main.py --cores 4                # Parallel execution
```

### Individual Scripts
```bash
py scripts/scrape_species.py                # Step 1
py scripts/consume_kafka.py                 # Step 2
py scripts/process_audio.py --lat 46 --lng 15   # Step 3
py scripts/generate_report.py --filter "eagle"  # Step 4
```

### Test Data
```bash
py scripts/download_audio.py                # Generate synthetic test audio files
py scripts/publish_observations.py --count 20    # Generate test Kafka messages
```

---

## Dashboard (Web UI)

Running at `http://localhost:5000`

**Features:**
- Service status monitoring (MongoDB, MinIO, Kafka)
- Pipeline step execution with live streaming output
- Audio file upload with automatic classification
- Species browser: searchable, sortable table with 1000 species
- Observations viewer: all Kafka observations with biological data columns
- Audio files viewer: uploaded files with classification results
- Report viewer: CSV report with fuzzy filter
- Reset button: clears all data for clean re-run

---

## Bonus Features

### GitHub Actions Workflow
- File: `.github/workflows/dionis-pipeline.yml`
- Manual trigger via `workflow_dispatch`
- Sets up MongoDB and MinIO as Docker service containers
- Runs full Snakemake pipeline with configurable parameters
- Uploads CSV report and logs as artifacts
- Separate visualization job (generates charts)

### Report Visualization (`visualize.py`)
- Generates 4-chart PNG: bar chart (top 15 species), scatter plot (confidence vs. sightings), pie chart (family distribution), summary statistics
- Optional interactive HTML report with Plotly
- Saved to `output/figures/`

---

## Testing

### Unit Tests (ORM.Tests)
The test project covers:
- PostgreSQL connection tests
- Controller endpoint tests (Patients, InsuranceInfo)
- Repository edge case tests

Run tests:
```bash
cd ORM.Tests
dotnet test
```

"""
Dionis — Single Entry Point
=============================
Thin CLI wrapper that invokes Snakemake programmatically.
Acts as the StartupFile for the Visual Studio Python project.

Usage:
    python scripts/main.py                       # run full pipeline
    python scripts/main.py --filter "sparrow"    # filter species in report
    python scripts/main.py --cores 4             # parallel execution
    python scripts/main.py --step scrape         # run a single step
"""

import argparse
import sys
from pathlib import Path

# Ensure the scripts/ package is importable when run directly
sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import load_config, setup_logging

logger = setup_logging("main")


def main() -> None:
    parser = argparse.ArgumentParser(
        description="Dionis — Bird Sightings Data Pipeline",
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""
Examples:
  python scripts/main.py
  python scripts/main.py --filter "Parus" --cores 2
  python scripts/main.py --step scrape   # run only the scrape step
  python scripts/main.py --verbose
        """,
    )
    parser.add_argument(
        "--config",
        default="config.yaml",
        help="Path to config.yaml (default: config.yaml)",
    )
    parser.add_argument(
        "--filter",
        default=None,
        help="Fuzzy species name filter for the final CSV report.",
    )
    parser.add_argument(
        "--cores",
        type=int,
        default=1,
        help="Number of Snakemake cores (default: 1).",
    )
    parser.add_argument(
        "--verbose",
        action="store_true",
        help="Enable verbose Snakemake output.",
    )
    parser.add_argument(
        "--step",
        default=None,
        choices=["scrape", "kafka", "audio", "report"],
        help="Run only a specific pipeline step.",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Force re-run of all steps (ignore cached outputs).",
    )
    parser.add_argument(
        "--dry-run",
        "-n",
        action="store_true",
        help="Show what Snakemake would do without executing.",
    )
    args = parser.parse_args()

    # Load config to ensure env overrides are applied
    config = load_config(args.config)

    # Build the Snakemake command
    snakefile = str(Path(__file__).resolve().parent.parent / "Snakefile")

    snakemake_cmd = [
        sys.executable, "-m", "snakemake",
        "--snakefile", snakefile,
        "--cores", str(args.cores),
    ]

    if args.verbose:
        snakemake_cmd.append("--printshellcmds")

    if args.force:
        snakemake_cmd.append("--forceall")

    if args.dry_run:
        snakemake_cmd.append("--dry-run")

    # Pass --filter through to the report step via Snakemake config
    if args.filter:
        snakemake_cmd.extend(["--config", f"filter={args.filter}"])

    if args.step:
        # Map step name to Snakemake rule
        rule_map = {
            "scrape": "scrape_species",
            "kafka": "consume_kafka",
            "audio": "process_audio",
            "report": "generate_report",
        }
        target_rule = rule_map[args.step]
        snakemake_cmd.append(target_rule)
        logger.info("Running single step: %s → rule '%s'", args.step, target_rule)
    else:
        # Default: target the 'all' rule (must be explicit since it's at end of file)
        snakemake_cmd.append("all")

    logger.info("Launching Snakemake: %s", " ".join(snakemake_cmd))

    import subprocess
    result = subprocess.run(snakemake_cmd, cwd=str(Path(__file__).resolve().parent.parent))

    if result.returncode == 0:
        logger.info("Pipeline finished successfully.")
    else:
        logger.error("Pipeline exited with code %d.", result.returncode)
        sys.exit(result.returncode)


if __name__ == "__main__":
    main()

"""
Dionis — Bonus: Report Visualization
======================================
Generates charts from the bird sightings CSV report.

Supported visualizations:
- Horizontal bar chart: Top 15 species by sightings
- Scatter plot: Avg confidence vs number of sightings
- Pie chart: Sightings distribution by taxonomic family

Output: PNG saved to output/ directory.
"""

import argparse
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Optional

import matplotlib
import matplotlib.pyplot as plt
import pandas as pd
import seaborn as sns

# Use a non-interactive backend suitable for script execution
matplotlib.use("Agg")

# Ensure the scripts/ package is importable when run directly
sys.path.insert(0, str(Path(__file__).resolve().parent))

from utils import load_config, setup_logging

logger = setup_logging("visualize")

# ── Seaborn style ──────────────────────────────────────────────────────────
sns.set_theme(style="whitegrid", palette="muted")
plt.rcParams["figure.dpi"] = 150


def visualize_report(
    csv_path: Optional[str] = None,
    output_dir: Optional[str] = None,
    top_n: int = 15,
) -> str:
    """Generate visualization charts from the bird statistics CSV.

    Args:
        csv_path: Path to the CSV report. Reads from config if None.
        output_dir: Directory for output PNGs. Defaults to 'output/'.
        top_n: Number of top species to show in the bar chart.

    Returns:
        Path to the generated PNG file.
    """
    config = load_config()

    if csv_path is None:
        csv_path = config["output"].get("csv_path", "./output/bird_statistics.csv")
    csv_path = str(Path(csv_path).resolve())

    if output_dir is None:
        output_dir = str(Path(csv_path).parent)

    logger.info("Reading CSV: %s", csv_path)

    if not Path(csv_path).exists():
        raise FileNotFoundError(f"CSV report not found: {csv_path}")

    df = pd.read_csv(csv_path)

    if df.empty:
        logger.warning("CSV is empty — nothing to visualize.")
        return ""

    # ── Prepare data ────────────────────────────────────────────────────
    # Ensure numeric columns
    for col in ("classified_sightings_count", "avg_confidence"):
        if col in df.columns:
            df[col] = pd.to_numeric(df[col], errors="coerce").fillna(0)

    # Top-N by sightings
    top_df = df.nlargest(top_n, "classified_sightings_count")

    # ── Create figure with subplots ─────────────────────────────────────
    fig, axes = plt.subplots(2, 2, figsize=(16, 12))
    fig.suptitle("Bird Sightings — Pipeline Report", fontsize=16, fontweight="bold")

    # --- Plot 1: Horizontal bar chart (Top N) ---
    ax1 = axes[0, 0]
    top_sorted = top_df.sort_values("classified_sightings_count")
    bars = ax1.barh(
        top_sorted["species_name"].astype(str),
        top_sorted["classified_sightings_count"],
        color=sns.color_palette("viridis", len(top_sorted)),
    )
    ax1.set_xlabel("Number of Classified Sightings")
    ax1.set_title(f"Top {top_n} Species by Sightings")
    # Add value labels
    for bar, val in zip(bars, top_sorted["classified_sightings_count"]):
        ax1.text(bar.get_width() + 0.2, bar.get_y() + bar.get_height() / 2,
                 str(int(val)), va="center", fontsize=8)

    # --- Plot 2: Scatter — confidence vs sightings ---
    ax2 = axes[0, 1]
    scatter = ax2.scatter(
        df["classified_sightings_count"],
        df["avg_confidence"],
        c=df["avg_confidence"],
        cmap="coolwarm",
        edgecolors="black",
        linewidth=0.3,
    )
    ax2.set_xlabel("Number of Classified Sightings")
    ax2.set_ylabel("Average Confidence")
    ax2.set_title("Confidence vs Sightings")
    ax2.set_xscale("log")
    # (Colorbar removed — num_observations not present in CSV)

    # --- Plot 3: Pie chart — family distribution (top 8 families) ---
    ax3 = axes[1, 0]
    if "family" in df.columns:
        family_counts = df["family"].value_counts()
        top_families = family_counts.nlargest(8)
        other_count = family_counts.iloc[8:].sum() if len(family_counts) > 8 else 0
        if other_count > 0:
            top_families["Other"] = other_count
        wedges, texts, autotexts = ax3.pie(
            top_families.values,
            labels=top_families.index,
            autopct="%1.1f%%",
            startangle=140,
            pctdistance=0.75,
        )
        for t in autotexts:
            t.set_fontsize(8)
        ax3.set_title("Sightings by Taxonomic Family")
    else:
        ax3.text(0.5, 0.5, "No family data available", ha="center", va="center",
                 transform=ax3.transAxes)
        ax3.set_title("Sightings by Family (N/A)")

    # --- Plot 4: Text summary table ---
    ax4 = axes[1, 1]
    ax4.axis("off")
    summary_lines = [
        f"Total species with sightings: {len(df)}",
        f"Total classified sightings:  {int(df['classified_sightings_count'].sum())}",
        f"Mean confidence score:       {df['avg_confidence'].mean():.3f}",
        f"Max sightings (single sp.):  {int(df['classified_sightings_count'].max())}",
        f"Generated: {datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M:%S UTC')}",
    ]
    for i, line in enumerate(summary_lines):
        ax4.text(0.1, 0.85 - i * 0.12, line, transform=ax4.transAxes,
                 fontsize=11, family="monospace")
    ax4.set_title("Summary Statistics")

    plt.tight_layout(rect=[0, 0, 1, 0.95])

    # ── Save ────────────────────────────────────────────────────────────
    timestamp = datetime.now(timezone.utc).strftime("%Y%m%d_%H%M%S")
    png_filename = f"bird_sightings_chart_{timestamp}.png"
    png_path = Path(output_dir) / png_filename
    Path(output_dir).mkdir(parents=True, exist_ok=True)
    fig.savefig(png_path, bbox_inches="tight", dpi=150)
    plt.close(fig)

    logger.info("Chart saved: %s", png_path)

    # ── Optional: also generate an interactive HTML version with Plotly ──
    _try_plotly_html(df, top_df, output_dir, timestamp)

    return str(png_path.resolve())


def _try_plotly_html(
    df: pd.DataFrame, top_df: pd.DataFrame, output_dir: str, timestamp: str
) -> None:
    """Optionally generate an interactive Plotly HTML report."""
    try:
        import plotly.express as px
        import plotly.graph_objects as go
    except ImportError:
        logger.debug("Plotly not installed — skipping HTML report.")
        return

    html_path = Path(output_dir) / f"bird_sightings_interactive_{timestamp}.html"

    fig_bar = px.bar(
        top_df.sort_values("classified_sightings_count"),
        x="classified_sightings_count",
        y="species_name",
        orientation="h",
        title=f"Top {len(top_df)} Species by Sightings",
        labels={"classified_sightings_count": "Sightings", "species_name": "Species"},
        color="classified_sightings_count",
        color_continuous_scale="Viridis",
    )

    fig_scatter = px.scatter(
        df,
        x="classified_sightings_count",
        y="avg_confidence",
        size=None,
        hover_name="species_name",
        title="Confidence vs Sightings",
        log_x=True,
        labels={
            "classified_sightings_count": "Sightings (log scale)",
            "avg_confidence": "Average Confidence",
        },
    )

    # Combine into one HTML page
    html_content = f"""
    <!DOCTYPE html>
    <html lang="en">
    <head>
        <meta charset="UTF-8">
        <title>Bird Sightings — Interactive Report</title>
        <script src="https://cdn.plot.ly/plotly-latest.min.js"></script>
        <style>
            body {{ font-family: 'Segoe UI', sans-serif; margin: 20px; background: #f5f5f5; }}
            .chart {{ margin-bottom: 40px; background: white; padding: 20px; border-radius: 8px; box-shadow: 0 2px 8px rgba(0,0,0,0.1); }}
            h1 {{ color: #2c3e50; }}
        </style>
    </head>
    <body>
        <h1>🪶 Bird Sightings — Pipeline Results</h1>
        <div class="chart">{fig_bar.to_html(full_html=False, include_plotlyjs=False)}</div>
        <div class="chart">{fig_scatter.to_html(full_html=False, include_plotlyjs=False)}</div>
    </body>
    </html>
    """

    html_path.write_text(html_content, encoding="utf-8")
    logger.info("Interactive HTML report saved: %s", html_path)


# ── CLI entry point ────────────────────────────────────────────────────────

def main() -> None:
    parser = argparse.ArgumentParser(description="Visualize bird sightings report")
    parser.add_argument(
        "--config",
        default="config.yaml",
        help="Path to config.yaml (default: config.yaml)",
    )
    parser.add_argument(
        "--csv",
        default=None,
        help="Path to the CSV report (default: from config).",
    )
    parser.add_argument(
        "--output-dir",
        default=None,
        help="Directory for output PNG (default: same as CSV).",
    )
    parser.add_argument(
        "--top",
        type=int,
        default=15,
        help="Number of top species in bar chart (default: 15).",
    )
    args = parser.parse_args()

    try:
        png_path = visualize_report(
            csv_path=args.csv,
            output_dir=args.output_dir,
            top_n=args.top,
        )
        if png_path:
            logger.info("Visualization complete: %s", png_path)
    except Exception as exc:
        logger.error("Visualization failed: %s", exc)
        sys.exit(1)


if __name__ == "__main__":
    main()

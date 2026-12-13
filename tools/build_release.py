"""Build the web assets alongside the API and worker for one release."""

import argparse
import subprocess
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def _web() -> None:
    subprocess.run(
        ["npm", "ci", "--prefix", "web", "--ignore-scripts"], cwd=ROOT, check=True
    )
    subprocess.run(["npm", "run", "build", "--prefix", "web"], cwd=ROOT, check=True)


def build(output: Path) -> None:
    """Wait for both builds before the workflow can package their outputs."""
    with ThreadPoolExecutor(max_workers=1) as pool:
        web = pool.submit(_web)
        # Keep the two projects ordered because they share intermediate files.
        for name in ("Api", "Worker"):
            project = f"src/OpenEtrm.{name}/OpenEtrm.{name}.csproj"
            subprocess.run(
                ["dotnet", "restore", project, "--locked-mode"], cwd=ROOT, check=True
            )
            subprocess.run(
                [
                    "dotnet",
                    "publish",
                    project,
                    "--no-restore",
                    "--no-self-contained",
                    "--configuration",
                    "Release",
                    "--output",
                    str(output / name.lower()),
                ],
                cwd=ROOT,
                check=True,
            )
        web.result()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    build(parser.parse_args().output)

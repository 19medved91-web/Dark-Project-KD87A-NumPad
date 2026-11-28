"""Production ARM GAM build entry point; no device or test execution."""
from pathlib import Path
import runpy
import sys
sys.dont_write_bytecode = True
if __name__ == "__main__":
    runpy.run_path(str(Path(__file__).resolve().parents[1] / "build_candidate.py"), run_name="__main__")

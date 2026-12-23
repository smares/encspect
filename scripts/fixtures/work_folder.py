"""A temporary work folder for a cross-check that goes away with the process: at its end, on a failure and on an interruption (Ctrl+C or a termination signal).

A cross-check writes decoded PCM of hundreds of megabytes, which must not collect in the temporary directory. A folder the caller names (`--work`, `--keep`) is not made here and is never removed.
"""

import atexit
import pathlib
import shutil
import signal
import sys
import tempfile


def temporary(prefix):
    """A new folder in the temporary directory, removed when the process exits."""
    folder = pathlib.Path(tempfile.mkdtemp(prefix=prefix))
    atexit.register(shutil.rmtree, folder, ignore_errors=True)
    # A termination signal ends the process without running the exit handlers: turn it into an exit.
    if signal.getsignal(signal.SIGTERM) == signal.SIG_DFL:
        signal.signal(signal.SIGTERM, lambda number, frame: sys.exit(128 + number))
    return folder

"""python -m procore_tracker [serve|sync]

serve  (default) start the dashboard and open it in your browser
sync   sync once without the dashboard, e.g. from Windows Task Scheduler
"""
import sys

from . import config, oauth, server, tracker


def main(argv):
    cmd = argv[1] if len(argv) > 1 else "serve"
    cfg = config.load()
    if cmd == "serve":
        server.serve(cfg, open_browser="--no-browser" not in argv)
    elif cmd == "sync":
        try:
            tracker.run_sync(cfg, interactive="--interactive" in argv)
        except (oauth.NotLoggedIn, tracker.AppNotAllowed, RuntimeError) as e:
            print(e)
            return 2
    else:
        print(__doc__)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))

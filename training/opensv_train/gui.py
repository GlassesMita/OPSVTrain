import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import webbrowser
from urllib.parse import parse_qs, urlsplit

from .engine import default_engine as csharp_engine
# Preserve existing imports of the job helpers from opensv_train.gui.
from .gui_jobs import Jobs, configuration, device_options, prepared_target, save_config, training_target


def handler(jobs, token, default_engine=None):
    page = Path(__file__).parent / "web/index.html"

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def reply(self, data, status=200, content_type="application/json"):
            body = json.dumps(data, ensure_ascii=False).encode() if content_type == "application/json" else data
            self.send_response(status)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.end_headers()
            self.wfile.write(body)

        def allowed(self):
            host = f"127.0.0.1:{self.server.server_port}"
            return (self.headers.get("Host") == host
                    and self.headers.get("Origin", "http://" + host) == "http://" + host
                    and secrets.compare_digest(self.headers.get("X-OpenSV-Token", ""), token))

        def do_GET(self):
            if self.path == "/" and self.headers.get("Host") == f"127.0.0.1:{self.server.server_port}":
                return self.reply(page.read_bytes(), content_type="text/html; charset=utf-8")
            if not self.allowed():
                return self.reply({"error": "拒绝访问"}, 403)
            if self.path == "/api/state":
                return self.reply(jobs.snapshot())
            if self.path == "/api/defaults":
                return self.reply({"engine": str(default_engine or csharp_engine()), **device_options()})
            if urlsplit(self.path).path == "/api/audio":
                state = jobs.snapshot()
                audio = state.get("audio")
                segment = parse_qs(urlsplit(self.path).query).get("segment", [None])[0]
                if segment is not None:
                    ids = [s["id"] for s in (state.get("preparation") or {}).get("segments", []) if s.get("split")]
                    if segment not in ids:
                        return self.reply({"error": "片段不存在"}, 404)
                    audio = str(Path(state["output"]) / "dataset" / (segment + ".wav"))
                if audio:
                    return self.reply(Path(audio).read_bytes(), content_type="audio/wav")
            return self.reply({"error": "不存在"}, 404)

        def do_POST(self):
            if not self.allowed():
                return self.reply({"error": "拒绝访问"}, 403)
            try:
                length = int(self.headers.get("Content-Length", "0"))
                if not 0 < length <= 65536:
                    raise ValueError("请求大小无效")
                values = json.loads(self.rfile.read(length))
                if not isinstance(values, dict):
                    raise ValueError("请求必须为对象")
                if self.path in ("/api/start", "/api/resume", "/api/prepare"):
                    jobs.start(values, resume=self.path.endswith("resume"), prepare=self.path.endswith("prepare"))
                elif self.path == "/api/stop":
                    jobs.stop()
                elif self.path == "/api/engine":
                    path = shutil.which(values.get("engine", "")) or values.get("engine", "")
                    if not Path(path).is_file():
                        raise ValueError("未找到引擎，请填写编译好的 opensv-cs 程序路径")
                    result = subprocess.run([path, "dataset", "condition", "--help"], capture_output=True,
                                            timeout=10, creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
                    if result.returncode != 0 or b"--phrase-seconds" not in result.stdout:
                        raise ValueError("该引擎不支持当前数据准备接口，请更新 OpenSV 引擎")
                    return self.reply({"message": "引擎可用，支持训练数据准备"})
                else:
                    return self.reply({"error": "不存在"}, 404)
                self.reply(jobs.snapshot())
            except (ValueError, OSError, TypeError, subprocess.TimeoutExpired) as error:
                self.reply({"error": str(error)}, 400)

    return Handler


def main():
    parser = argparse.ArgumentParser(description="OpenSV 本地训练界面")
    parser.add_argument("--port", type=int, default=0)
    parser.add_argument("--no-browser", action="store_true")
    parser.add_argument("--engine", type=Path, help="界面默认使用的 OpenSV 引擎")
    args = parser.parse_args()
    if args.engine:
        args.engine = args.engine.expanduser().resolve()
        if not args.engine.is_file():
            parser.error("找不到指定的 OpenSV 引擎")
    token = secrets.token_urlsafe(32)
    jobs = Jobs()
    server = ThreadingHTTPServer(("127.0.0.1", args.port), handler(jobs, token, args.engine))
    url = f"http://127.0.0.1:{server.server_port}/#" + token
    print(url, flush=True)
    if not args.no_browser:
        webbrowser.open(url)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        jobs.stop()
        print("正在保存训练进度；材料检查或渲染会在当前阶段结束后退出。", flush=True)
        if jobs.worker:
            jobs.worker.join()
    finally:
        server.server_close()


if __name__ == "__main__":
    main()

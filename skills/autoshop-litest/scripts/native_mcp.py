"""Local stdio client for the registered inovance-autoshop MCP. Python 3.11+."""
import json
import os
from pathlib import Path
import subprocess
import tomllib


def require(condition, message):
    if not condition:
        raise ValueError(message)


def save(path, data):
    with path.open("x", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=2)


class NativeMCP:
    def __init__(self):
        home = Path(os.environ.get("CODEX_HOME") or Path.home() / ".codex")
        config = tomllib.loads((home / "config.toml").read_text("utf-8-sig"))
        server = config.get("mcp_servers", {}).get("inovance-autoshop", {})
        self.exe = Path(server.get("command", ""))
        require(server.get("enabled", True) and self.exe.is_absolute() and self.exe.is_file()
                and self.exe.name.lower() == "inovance-autoshop-mcp.exe"
                and server.get("args") == ["serve"], "Check codex mcp get inovance-autoshop")
        self.env = {**os.environ, **server.get("env", {})}

    def call(self, folder, name, args):
        # One fresh process for each operation so reopened archives cannot use in-process state.
        messages = [
            dict(id=1, method="initialize", params=dict(protocolVersion="2025-03-26",
                 capabilities={}, clientInfo=dict(name="autoshop-litest", version="1"))),
            dict(method="notifications/initialized", params={}),
            dict(id=2, method="tools/list" if name == "tools" else "tools/call",
                 params={} if name == "tools" else dict(name="autoshop_" + name, arguments=args)),
        ]
        payload = "".join(json.dumps(dict(jsonrpc="2.0", **m), ensure_ascii=False) + "\n" for m in messages)
        proc = subprocess.run([self.exe, "serve"], cwd=folder, env=self.env, input=payload,
                              capture_output=True, timeout=240, encoding="utf-8",
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        require(proc.returncode == 0, f"MCP {name} exited {proc.returncode}: {proc.stderr[-500:]}")
        replies = {r["id"]: r for r in map(json.loads, filter(str.strip, proc.stdout.splitlines())) if "id" in r}
        identity = replies[1]["result"]["serverInfo"]
        require(identity["name"] == "inovance-autoshop-mcp", "MCP identity mismatch")
        require("result" in replies[2], str(replies[2].get("error", name)))
        result = replies[2]["result"]
        if name == "tools":
            data = dict(server=identity, names=[t["name"] for t in result["tools"]])
        else:
            content = result["content"][0]["text"]
            try:
                data = json.loads(content)
            except ValueError:
                data = dict(ok=False, error=content)
            data["mcpError"] = result.get("isError", False)
        if folder is not None:
            save(folder / (name + ".json"), data)
        return data

    def preflight(self, model, log=None):
        tools = self.call(log, "tools", {})
        for action in ("doctor", "list_models", "build_project", "inspect_project"):
            require("autoshop_" + action in tools["names"], f"Missing tool: {action}")
        doctor = self.call(log, "doctor", {})
        require(doctor.get("ok") and not doctor["mcpError"] and doctor.get("zeroGuiHeadlessReady"),
                doctor.get("error", "AutoShop worker is not ready"))
        for field in ("loadedDlls", "stToolchain"):
            status = doctor[field]
            require(status and all(status.values()), f"Unavailable {field}: {status}")
        models = self.call(log, "list_models", {})
        require(models.get("ok") and not models["mcpError"], "Model catalog unavailable")
        candidates = [m for m in models["models"] if m["architecture"] == "H530"
                      and m.get("supportsStAndFb") and m["model"].casefold() == model.casefold()]
        require(len(candidates) == 1, f"Use an exact H530 model from list_models, got {model}")
        return dict(server=tools["server"], tool_count=len(tools["names"]),
                    version=doctor["autoShopVersion"], model=candidates[0]["model"],
                    gcmModal=candidates[0]["gcmModal"], hardwareFile=candidates[0]["hardwareFile"])

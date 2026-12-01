#!/usr/bin/env python3
"""Creates an OpenRGB page in a Macro Deck profile through the host's MCP server.

The host only accepts an MCP access token, created in Macro Deck under Settings > AI clients and readable
from whatever client already configured the server (on this machine:
%USERPROFILE%\\.config\\opencode\\opencode.json). Pass it in MACRODECK_MCP_TOKEN; nothing here stores it.

    MACRODECK_MCP_TOKEN=mdmcp_... python tools/create-openrgb-page.py --profile Itai --dry-run
    MACRODECK_MCP_TOKEN=mdmcp_... python tools/create-openrgb-page.py --profile Itai

A page is a folder in Macro Deck's model. Each button is an `ActionButton` widget whose `flows` field is a
JSON *string* holding one `onShortPress` trigger; its child is the action block. That shape is taken from
a widget the app itself wrote, because both the widget's data and its flows are strings, not objects.

Run it twice and you get two pages: `apply_changes` has no "create or update" operation, and matching by
name would risk editing a page the user built by hand. Delete the page in the app to start over.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import urllib.error
import urllib.request

INTEGRATION_ID = "com.itaimarom.openrgb"
DEFAULT_ENDPOINT = "http://127.0.0.1:8193/mcp"


def param(name: str, kind: str, value: object) -> dict:
    """One action parameter, in the shape the editor stores: name, kebab-case type, value."""
    return {"name": name, "type": kind, "value": value}


SERVER = param("server", "dynamic-choice", "local")
SCOPE = param("scope", "choice", "all")

# (label, action id, parameters, background colour)
BUTTONS: list[tuple[str, str, list[dict], str]] = [
    ("Lights", "toggle-lights", [SERVER, SCOPE, param("fade", "duration", 250)], "#2f855a"),
    ("Red", "set-color", [SERVER, SCOPE, param("color", "color", "#ff2222"), param("fade", "duration", 300)], "#c53030"),
    ("Orange", "set-color", [SERVER, SCOPE, param("color", "color", "#ff8a00"), param("fade", "duration", 300)], "#b45309"),
    ("Violet", "set-color", [SERVER, SCOPE, param("color", "color", "#8a2be2"), param("fade", "duration", 300)], "#6b21a8"),
    ("Next profile", "cycle-profiles", [SERVER], "#1d4ed8"),
    (
        "Alert",
        "flash-alert",
        [SERVER, SCOPE, param("color", "color", "#ff2222"), param("duration", "duration", 1500), param("pulses", "number", 3)],
        "#b91c1c",
    ),
    ("Rescan", "rescan-devices", [SERVER], "#374151"),
    ("Album art", "start-ambient", [SERVER, SCOPE, param("fade", "duration", 600)], "#0f766e"),
    ("Stop art", "stop-ambient", [], "#4a5568"),
]

COLUMNS = 5


class McpError(RuntimeError):
    pass


class McpClient:
    """A deliberately small Streamable HTTP client: initialize, then tools/call."""

    def __init__(self, endpoint: str, token: str) -> None:
        self._endpoint = endpoint
        self._token = token
        self._session: str | None = None
        self._id = 0

    def _post(self, payload: dict) -> dict:
        self._id += 1
        payload["id"] = self._id
        request = urllib.request.Request(
            self._endpoint, data=json.dumps(payload).encode("utf-8"), method="POST"
        )
        request.add_header("Content-Type", "application/json")
        request.add_header("Accept", "application/json, text/event-stream")
        request.add_header("Authorization", f"Bearer {self._token}")

        if self._session:
            request.add_header("Mcp-Session-Id", self._session)

        try:
            with urllib.request.urlopen(request, timeout=180) as response:
                session = response.headers.get("Mcp-Session-Id")
                if session:
                    self._session = session
                raw = response.read().decode("utf-8")
        except urllib.error.HTTPError as error:
            detail = error.read().decode("utf-8", "replace")[:400]
            raise McpError(f"HTTP {error.code} from the MCP endpoint: {detail}") from error

        return self._parse(raw)

    @staticmethod
    def _parse(raw: str) -> dict:
        # Either one JSON document or server-sent events, one "data:" line per message.
        if raw.lstrip().startswith("{"):
            return json.loads(raw)

        for line in raw.splitlines():
            if line.startswith("data:"):
                return json.loads(line[5:].strip())

        raise McpError(f"Unreadable MCP reply: {raw[:200]!r}")

    def initialize(self) -> None:
        reply = self._post(
            {
                "jsonrpc": "2.0",
                "method": "initialize",
                "params": {
                    "protocolVersion": "2025-11-25",
                    "capabilities": {},
                    "clientInfo": {"name": "hermes-openrgb-page", "version": "1"},
                },
            }
        )
        self._check(reply)

    def call(self, tool: str, arguments: dict) -> dict:
        reply = self._post(
            {"jsonrpc": "2.0", "method": "tools/call", "params": {"name": tool, "arguments": arguments}}
        )
        result = self._check(reply)["result"]

        if result.get("isError"):
            text = " ".join(part.get("text", "") for part in result.get("content", []))
            raise McpError(f"{tool} failed: {text}")

        if result.get("structuredContent"):
            return result["structuredContent"]

        return json.loads(" ".join(part.get("text", "") for part in result.get("content", [])) or "{}")

    @staticmethod
    def _check(reply: dict) -> dict:
        if "error" in reply:
            raise McpError(f"{reply['error'].get('code')}: {reply['error'].get('message')}")
        return reply


def find_profile(client: McpClient, name: str) -> str:
    profiles = client.call("list", {"entity": "profiles"})["items"]

    for profile in profiles:
        if str(profile.get("name", "")).strip().casefold() == name.strip().casefold():
            return profile["id"]

    raise McpError(f"No profile named {name!r}. Found: {[p.get('name') for p in profiles]}")


def flow(action_id: str, label: str, parameters: list[dict]) -> str:
    return json.dumps(
        [
            {
                "triggerId": "onShortPress",
                "triggerType": "onShortPress",
                "triggerLabel": "Short Press",
                "children": [
                    {
                        "id": "onShortPress-0",
                        "type": "action",
                        "blockType": f"{INTEGRATION_ID}.{action_id}",
                        "label": label,
                        "color": "#3b82f6",
                        "integrationId": INTEGRATION_ID,
                        "actionId": action_id,
                        "parameters": parameters,
                    }
                ],
            }
        ]
    )


def widget_data(label: str, action_id: str, parameters: list[dict], colour: str) -> dict:
    return {
        "label": label,
        "backgroundColor": colour,
        "labelColor": "#ffffff",
        "labelPosition": "bottom",
        "fontSize": 6,
        "stateMode": False,
        "textAlign": "center",
        "labelShadow": True,
        "labelOutlineWidth": 1,
        "labelBoxBorderWidth": 1,
        "border": {"style": "off"},
        "iconColor": "#ffffff",
        "flows": flow(action_id, label, parameters),
    }


def build_changes(profile_id: str, page_name: str) -> list[dict]:
    changes: list[dict] = [
        {
            "op": "create",
            "entity": "folder",
            "ref": "page",
            "data": {"profileId": profile_id, "name": page_name},
        }
    ]

    for index, (label, action_id, parameters, colour) in enumerate(BUTTONS):
        changes.append(
            {
                "op": "create",
                "entity": "widget",
                "data": {
                    "folderId": "@page",
                    "type": "ActionButton",
                    "positionX": index % COLUMNS,
                    "positionY": index // COLUMNS,
                    "width": 1,
                    "height": 1,
                    "data": widget_data(label, action_id, parameters, colour),
                },
            }
        )

    return changes


def main() -> int:
    parser = argparse.ArgumentParser(description="Create an OpenRGB page in a Macro Deck profile.")
    parser.add_argument("--profile", default="Itai", help="Profile that receives the page")
    parser.add_argument("--page", default="OpenRGB", help="Name of the new page")
    parser.add_argument("--endpoint", default=DEFAULT_ENDPOINT, help="The host's MCP endpoint")
    parser.add_argument("--dry-run", action="store_true", help="Validate the batch without writing it")
    arguments = parser.parse_args()

    token = os.environ.get("MACRODECK_MCP_TOKEN")
    if not token:
        print(
            "MACRODECK_MCP_TOKEN is not set. Create a token in Macro Deck under Settings > AI clients.",
            file=sys.stderr,
        )
        return 2

    client = McpClient(arguments.endpoint, token)
    client.initialize()

    profile_id = find_profile(client, arguments.profile)
    changes = build_changes(profile_id, arguments.page)

    result = client.call("apply_changes", {"changes": changes, "dryRun": arguments.dry_run})
    problems = result.get("problems") or []

    if problems or not result.get("valid"):
        print(json.dumps(result, indent=2), file=sys.stderr)
        return 1

    if arguments.dry_run:
        print(f"valid: {len(changes)} changes would create page {arguments.page!r} with {len(BUTTONS)} buttons")
        return 0

    page_id = (result.get("createdIds") or {}).get("page")
    print(f"created page {arguments.page!r} in profile {arguments.profile!r} ({page_id})")

    widgets = client.call("list", {"entity": "widgets", "folderId": page_id})["items"]
    print(f"buttons: {len(widgets)}")

    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except McpError as error:
        print(f"error: {error}", file=sys.stderr)
        raise SystemExit(1) from error

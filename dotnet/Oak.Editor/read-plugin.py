"""Independent OPP/1 peer. Run only with the temporary smoke-test manifest."""
import json
import os
import pathlib
import sys


def call(key, method, params):
    print(json.dumps(dict(jsonrpc="2.0", id=key, method=method, params=params)), flush=True)
    answer = json.loads(input())
    while answer.get("method") == "session.ping":
        print(json.dumps(dict(jsonrpc="2.0", id=answer["id"], result={})), flush=True)
        answer = json.loads(input())
    assert answer["id"] == key, answer
    return answer


assert "OAK_LINKED_MEDIA" not in os.environ
again = pathlib.Path("again")
caps = ["project.read"] if again.exists() else ["project.read", "timeline.read", "media.read"]
hello = call("hello", "session.hello", dict(api=1, name="test", version="1",
                                            capabilities=caps + ["timeline.edit"]))
editing = pathlib.Path.cwd().name == "edit-test"
assert hello["result"]["granted"] == caps + (["timeline.edit"] if editing else []), hello
project = call(2, "project.get_info", {})["result"]
assert project["modified"] and project["path"] is None
seq, = project["sequences"]
assert seq["width"] == 640 and seq["height"] == 360
assert seq["fps"] == {"num": 30, "den": 1}
assert seq["duration"] == {"num": 1, "den": 1}
if not again.exists():
    item, = call(3, "media.list_footage", {})["result"]["footage"]
    assert item["name"] == "tone.mkv"
    assert call(4, "timeline.get_structure", {})["error"]["code"] == -32602
    error = call(5, "timeline.get_structure", {"sequence": "missing"})["error"]
    assert error["code"] == -32003 and error["data"]["entity"] == "missing"
    data = call("查询", "timeline.get_structure", {"sequence": seq["id"]})["result"]["sequence"]
    assert data["id"] == seq["id"] and item["path"] not in json.dumps(data)
    tracks = {t["type"]: t for t in data["tracks"] if t["clips"]}
    for kind in ["audio", "video"]:
        clip, = tracks[kind]["clips"]
        assert clip["footage"] == item["id"] and clip["enabled"], clip
        assert clip["in"] == clip["media_in"] == {"num": 0, "den": 1}
        assert clip["out"] == seq["duration"]
    if editing:
        def begin():
            return call(12, "edit.begin", {"label": "Test edits"})["result"]["txn"]

        def add(token):
            return call(13, "timeline.add_track", {"txn": token, "sequence": seq["id"], "type": "audio"})

        def live():
            return call(14, "timeline.get_structure", {"sequence": seq["id"]})["result"]["sequence"]["tracks"]

        assert add("unknown")["error"]["code"] == -32001
        txn = begin()
        conflict = call(10, "edit.begin", {"label": "Conflict"})["error"]
        assert conflict["code"] == -32002 and conflict["data"]["retry_after_ms"] > 0
        assert add(txn)["error"]["code"] == -32006
        assert live() == data["tracks"]
        created = add(txn)["result"]["track"]
        assert any(t["id"] == created for t in live())
        assert call(15, "edit.abort", {"txn": txn})["result"] == {}
        assert live() == data["tracks"]
        assert add(txn)["error"]["code"] == -32001
        txn = begin()
        created = add(txn)["result"]["track"]
        old = tracks["video"]["clips"][0]["id"]
        def bad_cut(clip, num, den):
            return call(18, "timeline.split_clip", {"txn": txn, "clip": clip, "time": {"num": num, "den": den}})["error"]

        missing = bad_cut("unknown", 1, 2)
        assert missing["code"] == -32003 and missing["data"]["entity"] == "unknown"
        assert bad_cut(old, 1, 0)["code"] == -32602
        for second in [-1, 0, 1]:
            error = bad_cut(old, second, 1)
            assert error["code"] == -32008 and error["data"]["reason"]
        response = call(16, "timeline.split_clip", {"txn": txn, "clip": old, "time": {"num": 1, "den": 2}})
        left, right = response["result"]["clips"]
        assert old == left and right != left
        assert call(17, "edit.commit", {"txn": txn})["result"] == {}
        assert any(t["id"] == created for t in live())
        assert [c["id"] for t in live() if t["type"] == "video" for c in t["clips"]] == [left, right]
        # Leave a live change behind and crash without sending edit.abort.
        pending = begin()
        assert "track" in add(pending)["result"]
        assert len(live()) == len(data["tracks"]) + 2
        pathlib.Path("queried").touch()
        sys.exit(1)
    else:
        assert call(13, "edit.begin", {"label": "blocked"})["error"]["code"] == -32000
        again.touch()
        sys.exit(1)
else:
    assert call(3, "media.list_footage", {})["error"]["code"] == -32000
    assert call(4, "timeline.get_structure", {"sequence": seq["id"]})["error"]["code"] == -32000
    event = "timeline.structure_changed"
    error = call(5, "events.subscribe", {"events": [event]})["error"]
    assert error["code"] == -32000 and error["data"]["event"] == event
for line in sys.stdin:
    msg = json.loads(line)
    if msg["method"] == "session.shutdown":
        pathlib.Path("queried.stopped").touch()
        break
    assert msg["method"] == "session.ping"
    print(json.dumps(dict(jsonrpc="2.0", id=msg["id"], result={})), flush=True)
    pathlib.Path("queried").touch()

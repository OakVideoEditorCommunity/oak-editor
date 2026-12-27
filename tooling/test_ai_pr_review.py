"""Exercise PR review authorization without network access or API credentials."""

import unittest
from unittest.mock import patch

import ai_pr_review as review


class ReviewTriggerTests(unittest.TestCase):
    repo = "owner/editor"

    def setUp(self):
        self.run = {
            "event": "pull_request", "conclusion": "success",
            "path": ".github/workflows/pr-preflight.yml",
            "head_repository": {"full_name": self.repo}, "head_sha": "a" * 40,
            "actor": {"login": "sender"}, "pull_requests": [{"number": 7}],
        }
        self.pr = {
            "state": "open", "number": 7, "draft": False, "user": {"login": "author"},
            "head": {"repo": {"full_name": self.repo}, "sha": self.run["head_sha"]},
            "base": {"repo": {"full_name": self.repo}, "ref": "main"},
        }

    def authorize(self, **changes):
        event = {"workflow_run": self.run | changes}
        with patch.object(review, "fetch_pr_state", return_value=self.pr), patch.object(
            review, "user_has_write_permission", side_effect=lambda _, login, token: login in ("author", "sender")
        ):
            return review.parse_trigger("workflow_run", event, self.repo, "fixture")[0]

    def test_repository_case_is_not_significant(self):
        self.pr["base"]["repo"]["full_name"] = self.repo.upper()
        self.assertEqual(self.authorize(head_repository={"full_name": "Owner/Editor"}), 7)

    def test_current_preflight_only(self):
        self.assertEqual(self.authorize(), 7)
        for change in [
            {"event": "push"}, {"conclusion": "cancelled"}, {"path": "other.yml"},
            {"head_repository": {"full_name": "fork/editor"}}, {"head_sha": "b" * 40},
            {"pull_requests": []}, {"pull_requests": [{"number": 7}, {"number": 8}]},
            {"actor": {"login": "outsider"}},
            {"actor": {"login": "sender", "type": "Bot"}},
        ]:
            with self.subTest(change=change):
                self.assertIsNone(self.authorize(**change))

    def test_live_pr_still_must_qualify(self):
        for change in [
            {"draft": True}, {"state": "closed"}, {"user": {"login": "outsider"}},
            {"base": self.pr["base"] | {"ref": "release/v0.6"}},
            {"head": self.pr["head"] | {"repo": {"full_name": "fork/editor"}}},
        ]:
            with self.subTest(change=change), patch.dict(self.pr, change):
                self.assertIsNone(self.authorize())

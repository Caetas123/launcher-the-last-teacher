import unittest

from plan_workflow import plan_for


class WorkflowPlanTests(unittest.TestCase):
    def test_independent_changes(self):
        cases = {
            "README.md": set(),
            "docs/setup.md": set(),
            "Tests/Program.cs": {"test"},
            "ReleaseTool/Program.cs": {"release-tool"},
            "installer/Setup.iss": {"installer", "release-inputs"},
            "scripts/build-installer.ps1": {"installer", "release-inputs"},
            "Desktop/MainWindow.xaml": {"installer", "release-inputs"},
            "patch-notes/launcher.json": {"installer", "release-inputs"},
            "launcher-version.txt": {"installer", "release-inputs"},
            "Core/Feed.cs": {"test", "release-tool", "installer", "release-inputs"},
            "Directory.Build.props": {"test", "release-tool", "installer", "release-inputs"},
        }
        for path, expected in cases.items():
            with self.subTest(path=path):
                for pull_request in (True, False):
                    plan = plan_for([path], pull_request=pull_request)
                    self.assertEqual({key for key, enabled in plan.items() if enabled}, expected)

    def test_workflow_changes_test_the_installer_in_a_pr_but_do_not_publish(self):
        paths = [".github/workflows/launcher.yml", "scripts/plan_workflow.py"]
        for pull_request in (True, False):
            with self.subTest(pull_request=pull_request):
                plan = plan_for(paths, pull_request=pull_request)
                self.assertEqual(plan["test"], pull_request)
                self.assertEqual(plan["release-tool"], pull_request)
                self.assertEqual(plan["installer"], pull_request)
                self.assertFalse(plan["release-inputs"])

    def test_mixed_change_keeps_both_checks(self):
        plan = plan_for(["README.md", "Tests/Program.cs", "Desktop/MainWindow.xaml"], pull_request=True)
        self.assertTrue(plan["test"] and plan["installer"] and plan["release-inputs"])
        self.assertFalse(plan["release-tool"])


if __name__ == "__main__":
    unittest.main()

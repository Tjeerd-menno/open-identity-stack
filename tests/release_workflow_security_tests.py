"""Offline regression checks for release validation and publishing."""

import os
import subprocess
import tempfile
import unittest
from pathlib import Path


WORKFLOW = (Path(__file__).resolve().parents[1] / ".github/workflows/release.yml").read_text(
    encoding="utf-8"
)
INSTALLER = Path(__file__).resolve().parents[1] / "deploy/windows-service/install-open-identity-stack.ps1"


def pwsh_steps(workflow=WORKFLOW):
    lines = workflow.splitlines()
    steps = []
    for index, line in enumerate(lines):
        if line != "        shell: pwsh":
            continue
        name = lines[index - 1].strip().removeprefix("- name: ")
        if lines[index + 1] != "        run: |":
            raise AssertionError(f"Unexpected run block for {name}")
        script_lines = []
        for script_line in lines[index + 2 :]:
            if script_line and not script_line.startswith("          "):
                break
            script_lines.append(script_line[10:])
        steps.append((name, "\n".join(script_lines) + "\n"))
    return steps


class ReleaseWorkflowSecurityTests(unittest.TestCase):
    def test_installer_default_finds_executable_in_release_layout(self):
        with tempfile.TemporaryDirectory() as directory:
            package = Path(directory) / "release with spaces"
            executable = package / "publish/OpenIdentityStack.Api.exe"
            executable.parent.mkdir(parents=True)
            executable.touch()
            env = os.environ.copy()
            env.update(OIS_INSTALLER=str(INSTALLER), OIS_PACKAGE=str(package))
            result = subprocess.run(
                ["pwsh", "-NoProfile", "-NonInteractive", "-Command", """
                    $ast = [System.Management.Automation.Language.Parser]::ParseFile(
                        $env:OIS_INSTALLER, [ref]$null, [ref]$null)
                    $parameter = $ast.ParamBlock.Parameters | Where-Object {
                        $_.Name.VariablePath.UserPath -eq 'InstallPath'
                    }
                    $expression = [scriptblock]::Create(
                        'param($PSScriptRoot) ' + $parameter.DefaultValue.Extent.Text)
                    $resolved = & $expression $env:OIS_PACKAGE
                    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf)) {
                        throw "Installer executable not found: $resolved"
                    }
                    Write-Output $resolved
                """],
                env=env,
                text=True,
                capture_output=True,
                check=False,
            )
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual(executable, Path(result.stdout.strip()))

    def test_pwsh_steps_do_not_interpolate_workflow_expressions(self):
        steps = pwsh_steps()
        self.assertEqual(3, len(steps))
        for name, script in steps:
            with self.subTest(step=name):
                self.assertNotIn("${{", script)

    def test_validation_accepts_supported_versions(self):
        for version in ("v1.2.3", "v1.2.3-rc.1"):
            for name, script in pwsh_steps():
                if name != "Resolve and validate release version":
                    continue
                with self.subTest(version=version):
                    result, env_file, _ = self.run_validation(script, version)
                    self.assertEqual(0, result.returncode, result.stderr)
                    self.assertIn(f"RELEASE_TAG={version}", env_file)
                    self.assertIn(f"PACKAGE_VERSION={version[1:]}", env_file)

    def test_release_upload_uses_validated_prerelease_status(self):
        windows_job = WORKFLOW.split("\n  windows-service:\n", 1)[1]
        script = dict(pwsh_steps(windows_job))["Resolve and validate release version"]
        for version, expected in (("v1.0.0-rc.3", "true"), ("v1.0.0", "false")):
            with self.subTest(version=version):
                result, env_file, _ = self.run_validation(script, version)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertIn(f"IS_PRERELEASE={expected}", env_file.splitlines())

        upload = windows_job.split("uses: softprops/action-gh-release@", 1)[1]
        inputs = upload.split("\n      - ", 1)[0].splitlines()
        self.assertIn("          prerelease: ${{ env.IS_PRERELEASE }}", inputs)

    def test_validation_rejects_quotes_and_subexpressions_without_execution(self):
        for name, script in pwsh_steps():
            if name != "Resolve and validate release version":
                continue
            for payload in (
                'v1.2.3"; Set-Content -LiteralPath "{marker}" -Value injected; #',
                'v1.2.3$(Set-Content -LiteralPath "{marker}" -Value injected)',
            ):
                with self.subTest(payload=payload):
                    result, env_file, marker_exists = self.run_validation(
                        script, payload
                    )
                    self.assertNotEqual(0, result.returncode)
                    self.assertFalse(marker_exists, result.stderr)
                    self.assertEqual("", env_file)

    def run_validation(self, script, version):
        with tempfile.TemporaryDirectory() as directory:
            marker = Path(directory) / "injected.txt"
            env_file = Path(directory) / "github-env.txt"
            script_file = Path(directory) / "validate.ps1"
            version = version.format(marker=marker.as_posix())
            # Simulate GitHub's expression expansion before the runner invokes pwsh.
            script_file.write_text(
                script.replace("${{ env.RELEASE_TAG }}", version), encoding="utf-8"
            )
            env = os.environ.copy()
            env.update(
                RELEASE_TAG=version,
                GITHUB_ENV=str(env_file),
                GITHUB_EVENT_NAME="push",
            )
            result = subprocess.run(
                ["pwsh", "-NoProfile", "-NonInteractive", "-File", str(script_file)],
                env=env,
                text=True,
                capture_output=True,
                check=False,
            )
            return (
                result,
                env_file.read_text(encoding="utf-8") if env_file.exists() else "",
                marker.exists(),
            )


if __name__ == "__main__":
    unittest.main()

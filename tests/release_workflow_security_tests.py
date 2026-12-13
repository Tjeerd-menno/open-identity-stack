"""Offline regression checks for release validation and publishing."""

import hashlib
import io
import json
import os
import re
import runpy
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch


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


class RehearsalTests(unittest.TestCase):
    root = Path(__file__).resolve().parents[1]
    tag = "v1.2.3-rc.4"
    zip_name = f"open-identity-stack-api-win-x64-{tag}.zip"
    zip_hash = "a" * 64
    images = {"RC_API": "api", "RC_MIGRATOR": "db-migrator", "RC_WEB": "management-web"}
    workflow = (root / ".github/workflows/rehearse-rc1.yml").read_text(encoding="utf-8")
    header, jobs = workflow.split("\njobs:\n")

    def setUp(self):
        self.env = {"RELEASE_TAG": self.tag, "ZIP_SHA256": self.zip_hash}
        self.release = {
            "tagName": self.tag, "isPrerelease": True, "isDraft": False,
            "assets": [{"name": self.zip_name, "digest": "sha256:" + self.zip_hash}],
        }
        self.checksum = f"{self.zip_hash.upper()}  {self.zip_name}\r\n"
        self.responses = {}
        for key, component in self.images.items():
            repo = f"tjeerd-menno/open-identity-stack-{component}"
            manifest = f"{repo}:{self.tag}".encode()
            digest = hashlib.sha256(manifest).hexdigest()
            self.env[key] = f"ghcr.io/{repo}@sha256:{digest}"
            self.responses[f"https://ghcr.io/token?service=ghcr.io&scope=repository:{repo}:pull"] = b'{"token":"test"}'
            self.responses[f"https://ghcr.io/v2/{repo}/manifests/{self.tag}"] = manifest

    def verify(self):
        def gh(command, **kwargs):
            self.assertEqual(["gh", "release"], command[:2])
            self.assertEqual(self.tag, command[3])
            if command[2] == "view":
                return json.dumps(self.release)
            self.assertEqual("download", command[2])
            self.assertIn(self.zip_name + ".sha256", command)
            return self.checksum

        def fetch(request, **kwargs):
            url = request if isinstance(request, str) else request.full_url
            return io.BytesIO(self.responses.pop(url))

        with (
            patch.dict(os.environ, self.env),
            patch("subprocess.check_output", gh),
            patch("urllib.request.urlopen", fetch),
            patch("sys.stdout", new_callable=io.StringIO),
        ):
            runpy.run_path(str(self.root / "scripts/rehearsal/verify-candidate.py"), run_name="__main__")

    def job_body(self, name):
        return re.split(r"\n  \S", self.jobs.split(f"  {name}:\n", 1)[1], maxsplit=1)[0]

    def test_all_clean_installs_share_the_verified_candidate(self):
        header, jobs = self.header, self.jobs
        self.assertIn("workflow_dispatch:\n    inputs:", header)
        for field in ("release_tag", "api_digest", "migrator_digest", "web_digest", "zip_sha256"):
            self.assertIn(f"      {field}:", header.splitlines())
        self.assertIn("  RELEASE_TAG: ${{ inputs.release_tag }}", header.splitlines())
        self.assertIn("  ZIP_SHA256: ${{ inputs.zip_sha256 }}", header.splitlines())
        for key, component in self.images.items():
            digest = key.removeprefix("RC_").lower() + "_digest"
            self.assertIn(f"  {key}: ghcr.io/tjeerd-menno/open-identity-stack-{component}@"
                          + "${{ inputs." + digest + " }}", header.splitlines())
        self.assertIn("run: python3 scripts/rehearsal/verify-candidate.py", self.job_body("verify-candidate"))
        for job, command in (("containers", "upgrade.sh fresh"), ("kubernetes", "kube-clean.sh"),
                             ("windows", "windows-install.ps1")):
            body = self.job_body(job)
            self.assertIn("    needs: verify-candidate", body.splitlines())
            self.assertIn(command, body)
        self.assertNotRegex(jobs, r"(?m)^\s+(RC_API|RC_WEB|RC_MIGRATOR|RELEASE_TAG|ZIP_SHA256):")
        windows = self.job_body("windows")
        self.assertIn("-ReleaseTag $env:RELEASE_TAG", windows)
        self.assertIn("-ExpectedZipSha256 $env:ZIP_SHA256", windows)
        self.assertIn("-MigratorDigest ($env:RC_MIGRATOR.Split('@')[1])", windows)
        self.assertIn("REHEARSAL_RUNNER_ENVIRONMENT: ${{ runner.environment }}", windows)
        self.verify()
        self.assertFalse(self.responses)

    def test_recovery_pairs_verified_hosts_without_an_upgrade(self):
        self.assertIn("      include_recovery:", self.header.splitlines())
        self.assertNotIn("include_upgrade", self.workflow)
        self.assertNotRegex(self.workflow, r"\bBASE_(?:API|MIGRATOR|WEB)\b")
        for job, wait, mode, artifact in (
            ("backup", "wait-key", "export", "backup.cms"),
            ("recovery", "wait-backup", "restore", "recipient.crt"),
        ):
            body = self.job_body(job)
            self.assertIn("    needs: verify-candidate", body.splitlines())
            self.assertIn("    if: inputs.include_recovery", body.splitlines())
            self.assertLess(body.index(f"upgrade-transfer.sh {wait}"), body.index(f"upgrade.sh {mode}"))
            self.assertIn("path: ${{ runner.temp }}/ois-transfer/" + artifact, body)
        transfer = (self.root / "scripts/rehearsal/upgrade-transfer.sh").read_text(encoding="utf-8")
        self.assertIn("peer=backup ;;", transfer)
        self.assertIn("peer=recovery ;;", transfer)

        script = (self.root / "scripts/rehearsal/upgrade.sh").read_text(encoding="utf-8")
        self.assertNotRegex(script, r"\bBASE_(?:API|MIGRATOR|WEB)\b")
        restore, source = script.split("recover() {", 1)[1].split("phase=prepare")
        for host in (restore, source):
            self.assertEqual(["RC_MIGRATOR", "RC_API", "RC_WEB"], re.findall(
                r'(?m)^\s*(?:migrate|start_api|start_web) "\$(\w+)"', host))
        self.assertNotIn("bootstrap", restore)
        self.assertIn('upgrade_flows.py" recovery', restore)
        self.assertIn('upgrade_flows.py" populate', source)
        self.assertIn("openssl cms -encrypt", source)
        self.assertIn("openssl cms -decrypt", restore)

    def test_recovery_checks_pre_backup_refresh_and_session_revocation(self):
        flows = runpy.run_path(str(self.root / "scripts/rehearsal/upgrade_flows.py"))
        admin = {"subject": "admin"}
        sessions = iter(([], [{"id": "disposable"}]))
        refreshes = []
        session_requests = []

        def refresh(value):
            refreshes.append(value)
            if value == "disposable":
                raise RuntimeError("400 invalid_grant")
            return {"access_token": "admin"}

        def request(path, method="GET", token=None):
            if path == "/api/me":
                return {"permissions": ["users:read"]} if token == "machine" else admin
            if path.startswith("/api/admin/sessions?"):
                return {"items": next(sessions)}
            if path == "/api/admin/sessions/disposable":
                session_requests.append(method)
                return {"status": "Revoked"}
            self.assertEqual("/api/admin/users", path)

        tokens = iter([{"access_token": "admin", "refresh_token": "fresh"},
                       {"refresh_token": "disposable"}])
        snapshot = {"administrator": admin}
        with tempfile.TemporaryDirectory() as temp:
            (Path(temp) / "registrations.json").write_text(json.dumps(snapshot))
            (Path(temp) / "recovery-refresh.secret").write_text("pre-backup")
            verify = flows["verify"]
            with (
                patch.dict(verify.__globals__, directory=lambda: Path(temp), request=request,
                           browser_tokens=lambda: next(tokens), registration_snapshot=lambda _: snapshot,
                           machine_tokens=lambda: {"access_token": "machine"}, redeem_refresh=refresh),
                patch("sys.stdout", new_callable=io.StringIO),
            ):
                verify("recovery")
        self.assertEqual(["DELETE", "GET"], session_requests)
        self.assertEqual(["fresh", "pre-backup", "disposable"], refreshes)

    def test_windows_rejects_self_hosted_runner(self):
        # Exercise only parameter binding and the guard, never machine setup.
        installer = (self.root / "scripts/rehearsal/windows-install.ps1").read_text(encoding="utf-8")
        guard, _ = installer.split("if (!$env:OIS_REHEARSAL_PHASE_FILE)", 1)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "guard.ps1"
            path.write_text(guard, encoding="utf-8")
            result = subprocess.run(
                ["pwsh", "-NoProfile", "-NonInteractive", "-File", str(path),
                 "-ReleaseTag", self.tag, "-ExpectedZipSha256", self.zip_hash,
                 "-MigratorDigest", self.env["RC_MIGRATOR"].split("@")[1]],
                env=dict(os.environ, GITHUB_ACTIONS="true", REHEARSAL_RUNNER_ENVIRONMENT="self-hosted"),
                text=True, capture_output=True, check=False,
            )
            self.assertNotEqual(0, result.returncode)
            self.assertIn("GitHub-hosted", result.stderr)

    def test_invalid_inputs_fail_before_lookup(self):
        for key, value in (("RELEASE_TAG", "v1.2.3"), ("RELEASE_TAG", self.tag + "\n"),
                           ("RELEASE_TAG", self.tag + "$(id)"), ("ZIP_SHA256", "0" * 63),
                           ("RC_API", self.env["RC_WEB"]), ("RC_WEB", self.env["RC_WEB"] + "\n")):
            with self.subTest(key=key, value=value), patch.dict(self.env, {key: value}):
                with self.assertRaises(ValueError):
                    self.verify()

    def test_rejects_unpublished_or_mismatched_release(self):
        for change in ({"isDraft": True}, {"isPrerelease": False}, {"tagName": "v1.2.3-rc.3"},
                       {"assets": []}, {"assets": [{"name": self.zip_name, "digest": "sha256:" + "b" * 64}]}):
            with self.subTest(change=change), patch.dict(self.release, change):
                with self.assertRaises(ValueError):
                    self.verify()
        for checksum in (f"{self.zip_hash} other.zip", f"{'b' * 64} {self.zip_name}"):
            self.checksum = checksum
            with self.assertRaises(ValueError):
                self.verify()

    def test_rejects_mismatched_image_pins(self):
        for key in self.images:
            wrong = self.env[key].split(":")[0] + ":" + "f" * 64
            with self.subTest(image=key), patch.dict(self.responses), patch.dict(self.env, {key: wrong}):
                with self.assertRaisesRegex(ValueError, key):
                    self.verify()


if __name__ == "__main__":
    unittest.main()

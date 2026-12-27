"""Local engine prototype. No listener, downloads, Rhino imports or ML imports here."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import stat
import struct
import subprocess
import sys
import time
import uuid

sys.path.insert(0, str(Path(__file__).absolute().parent))
from mflux_backend import MfluxBackend
from sdcpp_backend import FLUX2_MODEL_ID, PACKAGE_BACKENDS, SdcppBackend
from common import EngineError, WorkerLock, default_state_directory
import model_store

# The reviewed model adapters. Each names the engine profile its receipts carry.
BACKENDS = (MfluxBackend, SdcppBackend, *PACKAGE_BACKENDS)


def backend_for_directory(path):
    """Pick the adapter for an explicit model-folder action by the folder's
    recognised layout. Native packages resolve through the same bounded matcher
    as folder inspection; a folder holding two complete packages is ambiguous
    and fails closed rather than being verified under an arbitrary profile."""
    from sdcpp_backend import match_native_layout
    root = Path(path)
    if root.is_dir():
        files = set()
        pending = [root]
        nodes = 0
        while pending and nodes <= 4096:
            with os.scandir(pending.pop()) as entries:
                for item in entries:
                    nodes += 1
                    if nodes > 4096:
                        break
                    info = item.stat(follow_symlinks=False)
                    if stat.S_ISDIR(info.st_mode):
                        pending.append(Path(item.path))
                    elif stat.S_ISREG(info.st_mode):
                        files.add(Path(item.path).relative_to(root).as_posix())
        match = match_native_layout(files)
        if match["status"] == "exact":
            return match["backend"]()
        if match["status"] == "ambiguous":
            raise EngineError("ambiguousModel", "This folder contains more than one complete model package. Choose a more specific folder.")
    for candidate in BACKENDS:
        if candidate.compatible_folder(root):
            return candidate()
    raise EngineError("unknownModel", "No reviewed adapter recognises this model folder.")


def select_backend(installation=None):
    """Pick the adapter by the verification receipt's engine profile, or by the
    one backend whose runtime this computer can actually start. Nothing is
    silently substituted: an unknown profile or absent runtime fails closed."""
    if installation:
        profile = model_store.profile_of(Path(installation).absolute())
        for candidate in BACKENDS:
            if candidate.profile == profile:
                return candidate(Path(installation).absolute())
        raise EngineError("unsupportedRuntime", "The verification record names an engine profile without a reviewed adapter.")
    for candidate in BACKENDS:
        if candidate.platform_ready():
            return candidate()
    raise EngineError("backendUnavailable", "No reviewed local engine runs on this computer.")

VERSION = "managed-engine-prototype-1"
MAX_IMAGE_BYTES = 16 * 1024 * 1024
MAX_PROMPT_BYTES = 2048
OBJECTIVE = (
    "Preserve the captured architecture and camera: geometry, proportions, openings, "
    "stairs, sections, object placement and composition. Change representation and "
    "appearance only. Geometric deviations are defects to reduce; generative output "
    "cannot guarantee exact preservation."
)
VISIBLE_GEOMETRY = (
    "Keep the camera, framing and perspective fixed. Preserve the exact shapes, proportions, positions and "
    "material boundaries in the image. Keep every opening clear and every continuous surface intact. Change only the visual style."
)
TERMINAL = {"completed", "failed", "cancelled"}


def memory_sample():
    """Return physical memory and a pressure estimate in bytes, when available."""
    try:
        if sys.platform == "darwin":
            physical = int(subprocess.check_output(["/usr/sbin/sysctl", "-n", "hw.memsize"], timeout=1))
            pressure = subprocess.check_output(["/usr/bin/memory_pressure", "-Q"], text=True, timeout=1)
            line = next(line for line in pressure.splitlines() if line.startswith("System-wide memory free percentage:"))
            percent = int(line.rsplit(":", 1)[1].strip().rstrip("%"))
            return physical, physical * percent // 100
        if sys.platform == "linux":
            keys = {"MemTotal", "MemAvailable"}
            with open("/proc/meminfo", encoding="ascii") as stream:
                values = {key: int(value.split()[0]) * 1024 for line in stream
                          for key, _, value in [line.partition(":")] if key in keys}
            return values["MemTotal"], values["MemAvailable"]
    except (OSError, ValueError, StopIteration, KeyError, subprocess.SubprocessError):
        pass
    return None


def sample_resident_bytes(backend, pid):
    try:
        return backend.resident_bytes(pid)
    except (OSError, ValueError, subprocess.SubprocessError):
        return None


def memory_failure(maximum_worker_bytes, continuing=False):
    if maximum_worker_bytes is None:
        return None
    sample = memory_sample()
    if sample is None:
        return None  # The worker's own resident budget still applies.
    physical, available = sample
    if not continuing and physical < maximum_worker_bytes + 2 * 1024**3:
        return "modelMemoryFit"
    if available < (768 if continuing else 1536) * 1024**2:
        return "systemMemoryPressure"
    return None


def private_directory(path):
    path = Path(path).absolute()
    if os.name == "nt" and str(path).startswith("\\\\"):
        raise EngineError("invalidStorage", "Private engine storage must be on this computer.")
    if any(p.is_symlink() for p in [path, *path.parents]):
        raise EngineError("invalidStorage", "Private storage must not use symbolic links.")
    path.mkdir(mode=0o700, parents=True, exist_ok=True)
    if os.name != "nt":
        path.chmod(0o700)
    return path


def write_json(path, value):
    path = Path(path)
    temporary = path.with_name("." + uuid.uuid4().hex + ".tmp")
    try:
        with os.fdopen(os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w", encoding="utf-8") as stream:
            json.dump(value, stream, ensure_ascii=False, allow_nan=False)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def read_bytes(path, maximum):
    path = Path(path)
    if path.is_symlink() or not path.is_file():
        raise EngineError("invalidFile", "Expected a regular local file.")
    with path.open("rb") as stream:
        data = stream.read(maximum + 1)
    if len(data) > maximum:
        raise EngineError("inputTooLarge", "The input exceeds its byte limit.")
    return data


def read_json(path):
    return json.loads(read_bytes(path, 65536).decode("utf-8"))


def png_size(data):
    # The backend must fully decode as well; this bounds the process before it starts.
    if len(data) < 33 or data[:8] != b"\x89PNG\r\n\x1a\n" or data[8:16] != b"\x00\x00\x00\rIHDR":
        raise EngineError("invalidImage", "The reference must be a PNG image.")
    width, height = struct.unpack(">II", data[16:24])
    if (min(width, height) < 128 or max(width, height) > 1536 or
            width * height > 1572864 or width % 64 or height % 64):
        raise EngineError("unsupportedFrame", "Use a prepared frame divisible by 64, at most 1536 pixels per edge and 1.5 megapixels.")
    return width, height


def worker_environment(job):
    # Pass no cloud credentials or user-defined Python import path to the worker.
    allowed = {"PATH", "SYSTEMROOT", "WINDIR", "TMP", "TEMP", "LANG", "LC_ALL", "LOCALAPPDATA", "USERPROFILE"}
    env = {key: value for key, value in os.environ.items() if key.upper() in allowed}
    env.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1",
               HF_HOME=str(job / "cache"), DO_NOT_TRACK="1", TOKENIZERS_PARALLELISM="false")
    if os.environ.get("VISOLOOM_ENGINE_DIAGNOSTICS") == "1":
        env["VISOLOOM_ENGINE_DIAGNOSTICS"] = "1"
    return env


def stop_worker(process):
    if process.poll() is None:
        if os.name == "nt":
            process.kill()
        else:
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
    process.wait(timeout=10)


class Engine:
    def __init__(self, root, backend=None, timeout_seconds=900):
        self.root = private_directory(root)
        self.backend = backend or MfluxBackend()
        self.timeout_seconds = timeout_seconds

    def job_directory(self, job_id):
        try:
            identifier = str(uuid.UUID(job_id))
        except (ValueError, AttributeError):
            raise EngineError("invalidJobId", "A UUID job identity is required.") from None
        return self.root / identifier

    def status(self, job_id):
        path = self.job_directory(job_id)
        if not (path / "state.json").is_file():
            raise EngineError("jobNotFound", "This engine has no record of that job.")
        record = read_json(path / "state.json")
        if record["state"] not in TERMINAL:
            record["cancelRequested"] = (path / "cancel.json").exists()
            if (path / "progress.json").is_file():
                live = read_json(path / "progress.json")
                record["phase"] = live["phase"]
                for key, value in live.items():
                    if key not in ("step", "steps", "secondsPerStep", "etaSeconds"):
                        continue
                    if isinstance(value, bool) or not isinstance(value, (int, float)):
                        continue
                    record[key] = value
        return record

    def cancel(self, job_id):
        record = self.status(job_id)
        if record["state"] not in TERMINAL:
            write_json(self.job_directory(job_id) / "cancel.json", {"requested": True})
        # Requesting cancellation does not itself claim that inference has stopped.
        return self.status(job_id)

    def recover(self):
        # Called only with the OS worker lock held: no live coordinator is abandoned.
        with WorkerLock(self.root, ".inference.lock"):
            for path in self.root.iterdir():
                if path.is_dir() and not path.is_symlink() and (path / "state.json").is_file():
                    record = read_json(path / "state.json")
                    if record["state"] not in TERMINAL:
                        record.update(state="failed", failure="coordinatorStopped", updatedAt=time.time())
                        write_json(path / "state.json", record)

    def edit(self, job_id, reference_path, prompt_path, model_directory, steps=None):
        job = self.job_directory(job_id)
        reference = read_bytes(reference_path, MAX_IMAGE_BYTES)
        width, height = png_size(reference)
        prompt = read_bytes(prompt_path, MAX_PROMPT_BYTES).decode("utf-8")
        visible_geometry = self.backend.model_id == FLUX2_MODEL_ID and VISIBLE_GEOMETRY in prompt
        if "\x00" in prompt or (OBJECTIVE not in prompt and not visible_geometry):
            raise EngineError("invalidPrompt", "Keep the preservation objective in the prepared prompt.")
        model_path = Path(model_directory).resolve()
        if os.name == "nt" and str(model_path).startswith("\\\\"):
            raise EngineError("invalidModel", "This computer's model must be on a local disk.")
        parameters = dict(self.backend.parameters)
        if steps is not None:
            # The user's only generation knob: the profile's own worker rejects
            # a value outside its recipe bounds, so the request stays honest.
            parameters["steps"] = steps
        request = {"version": VERSION, "modelId": self.backend.model_id, "backend": self.backend.identifier,
                   "modelDirectory": str(model_path), "prompt": prompt, "width": width, "height": height,
                   "parameters": parameters}
        if getattr(self.backend, "installation", None):
            request["installation"] = str(self.backend.installation)
        source_hash = hashlib.sha256(reference).hexdigest()
        with WorkerLock(self.root):
            self.recover()
            # Hash the complete compatible model folder, not just its path/name.
            model_digest = self.backend.fingerprint(model_path)
            request["modelDigest"] = model_digest
            digest = hashlib.sha256(json.dumps(request, sort_keys=True).encode() + reference).hexdigest()
            if job.exists():
                record = self.status(job_id)
                if record["requestDigest"] != digest:
                    raise EngineError("idempotencyConflict", "This job identity already belongs to different content.")
                return record
            check = self.backend.check(model_path)
            if not check["available"]:
                raise EngineError(check["code"], check["message"])
            maximum_worker_bytes = getattr(self.backend, "maximum_resident_bytes", None)
            if failure := memory_failure(maximum_worker_bytes):
                raise EngineError(failure,
                                  "There is not enough available memory to start this local render.")
            private_directory(job)
            record = {"jobId": str(uuid.UUID(job_id)), "requestDigest": digest, "state": "running",
                      "createdAt": time.time(), "updatedAt": time.time(), "cancelRequested": False,
                      "sourceSha256": source_hash, "modelDigest": model_digest, "modelId": self.backend.model_id,
                      "backend": self.backend.identifier, "width": width, "height": height}
            write_json(job / "request.json", request)
            with os.fdopen(os.open(job / "reference.png", os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb") as stream:
                stream.write(reference)
            write_json(job / "state.json", record)
            process = None
            try:
                process = subprocess.Popen(self.backend.command(job), cwd=job, env=worker_environment(job),
                                           stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                           start_new_session=os.name != "nt")
                deadline = time.monotonic() + self.timeout_seconds
                missed_samples = 0
                next_memory_check = time.monotonic()
                next_pressure_check = next_memory_check + 3
                while process.poll() is None:
                    if (job / "cancel.json").exists() or time.monotonic() >= deadline:
                        stop_worker(process)
                        record.update(state="cancelled" if (job / "cancel.json").exists() else "failed",
                                      cancelRequested=(job / "cancel.json").exists(), failure="timeout" if time.monotonic() >= deadline else None)
                        break
                    if maximum_worker_bytes is not None and time.monotonic() >= next_memory_check:
                        resident = sample_resident_bytes(self.backend, process.pid)
                        next_memory_check = time.monotonic() + 1
                        # A missing sample is common at process exit. Never let a
                        # prolonged monitor failure silently remove the budget.
                        missed_samples = missed_samples + 1 if resident is None else 0
                        if missed_samples >= 3 and process.poll() is None:
                            stop_worker(process)
                            record.update(state="failed", failure="memoryMonitorUnavailable")
                            break
                        if resident is not None and resident > maximum_worker_bytes:
                            stop_worker(process)
                            record.update(state="failed", failure="memoryBudget", observedResidentBytes=resident)
                            break
                    if time.monotonic() >= next_pressure_check:
                        next_pressure_check = time.monotonic() + 3
                        if memory_failure(maximum_worker_bytes, continuing=True):
                            stop_worker(process)
                            record.update(state="failed", failure="systemMemoryPressure")
                            break
                    time.sleep(0.05)
                else:
                    if (job / "cancel.json").exists():
                        record.update(state="cancelled", cancelRequested=True)
                    elif process.returncode != 0:
                        record.update(state="failed", failure="workerFailed")
                        if (job / "failure.json").is_file():
                            failure = read_json(job / "failure.json").get("code")
                            if failure in {"promptTooLong", "invalidImage", "missingLocalComponents", "runtimeMismatch", "unsupportedRuntime", "gpuTimeout", "installationChanged", "stepsOutsideRecipe", "engineBusy"}:
                                record["failure"] = failure
                    else:
                        output = read_bytes(job / "result.png", MAX_IMAGE_BYTES)
                        if png_size(output) != (width, height):
                            raise EngineError("invalidResult", "The engine returned a different frame.")
                        evidence = read_json(job / "result.json")
                        output_hash = hashlib.sha256(output).hexdigest()
                        if evidence.get("sourceSha256") != source_hash or evidence.get("outputSha256") != output_hash:
                            raise EngineError("invalidResult", "The result does not match this job.")
                        if getattr(self.backend, "installation", None):
                            evidence_acceptance = {"backend": self.backend.identifier, "width": width, "height": height}
                            runner_pin = self.backend.runner_pin() if hasattr(self.backend, "runner_pin") else None
                            if runner_pin:
                                evidence_acceptance["runnerSha256"] = runner_pin
                            model_store.accept(self.backend.installation, model_digest,
                                               evidence_acceptance,
                                               profile=self.backend.profile)
                        record.update(state="completed", outputSha256=output_hash, outputBytes=len(output),
                                      consumedPasses=["reference"], result=evidence,
                                      warnings=["Compare geometry and materials with the reference; preservation is an objective."])
            except KeyboardInterrupt:
                if process is not None:
                    stop_worker(process)
                record.update(state="cancelled", cancelRequested=True)
            except Exception:
                if process is not None:
                    stop_worker(process)
                record.update(state="failed", failure="workerFailed")
            finally:
                # A force-stopped worker cannot clean up its own live preview.
                # A locked file must not leave the job marked as running.
                discard = ["preview.png"]
                if record["state"] != "completed":
                    discard.extend(["result.png", "result.json"])
                for name in discard:
                    try:
                        (job / name).unlink(missing_ok=True)
                    except OSError:
                        record["cleanupIncomplete"] = True
                record["updatedAt"] = time.time()
                write_json(job / "state.json", record)
            return record


MAX_INSTALLATIONS = 32
MAX_CONFIG_BYTES = 65536


def installed_models(configuration):
    """List verified model files without probing the runner or importing ML libraries."""
    try:
        config = json.loads(read_bytes(configuration, MAX_CONFIG_BYTES))
    except (EngineError, OSError, ValueError):
        return []
    installations = config.get("installations", []) if isinstance(config, dict) else []
    if not isinstance(installations, list) or len(installations) > MAX_INSTALLATIONS:
        return []
    models = []
    for entry in installations:
        try:
            receipt, directory = Path(entry["installation"]), Path(entry["modelDirectory"])
            if not receipt.is_absolute() or not directory.is_absolute():
                continue
            profile = model_store.profile_of(receipt)
            backend = next((backend for backend in BACKENDS if backend.profile == profile), None)
            if backend:
                model_store.checked(receipt, directory, profile=profile)
                models.append(backend.model_id)
        except (EngineError, KeyError, OSError, TypeError, ValueError):
            continue
    return list(dict.fromkeys(models))


def register_installation(configuration, receipt, model_directory):
    """Add or update one installation entry in the desktop-owned configuration.
    The single host-side registration operation for both download and manual
    link paths (expansion plan A2). Reads the latest state under an OS lock,
    preserves unrelated entries and trusted Python/script paths, validates the
    prospective record, and replaces the file atomically with private
    permissions. A repeated registration of the same copy is success; a second
    copy of the same profile keeps the current active entry until the user
    chooses to replace it."""
    configuration = Path(configuration).absolute()
    receipt = Path(receipt).absolute()
    model_directory = Path(model_directory).absolute()
    if any(p.is_symlink() for p in [configuration, *configuration.parents]):
        raise EngineError("invalidStorage", "The engine configuration must not use symbolic links.")
    if not receipt.is_absolute() or not model_directory.is_absolute():
        raise EngineError("invalidStorage", "Installation paths must be absolute.")
    if os.name == "nt" and (str(receipt).startswith("\\\\") or str(model_directory).startswith("\\\\")):
        raise EngineError("invalidStorage", "Installation paths must be on a local disk.")
    private_directory(configuration.parent)
    # The lock covers the complete read-modify-write cycle so concurrent
    # registrations cannot overwrite each other's entries.
    with WorkerLock(configuration.parent, ".registration.lock"):
        return _register_installation_locked(configuration, receipt, model_directory)


def _register_installation_locked(configuration, receipt, model_directory):
    """The registration body, called with the configuration lock held."""
    # Validate the prospective record before touching the configuration.
    profile = model_store.profile_of(receipt)
    backend = next((b for b in BACKENDS if b.profile == profile), None)
    if backend is None:
        raise EngineError("unsupportedRuntime", "The verification record names an engine profile without a reviewed adapter.")
    model_store.checked(receipt, model_directory, profile=profile)
    # Read the latest state.
    if configuration.is_file():
        config = json.loads(read_bytes(configuration, MAX_CONFIG_BYTES))
        if not isinstance(config, dict):
            raise EngineError("invalidStorage", "The engine configuration is unreadable.")
    else:
        config = {}
    installations = config.get("installations", [])
    if not isinstance(installations, list):
        raise EngineError("invalidStorage", "The engine configuration has an invalid installation list.")
    entry = {"installation": str(receipt), "modelDirectory": str(model_directory)}
    # Repeated registration of the same copy is success.
    for existing in installations:
        if (existing.get("installation") == str(receipt)
                and existing.get("modelDirectory") == str(model_directory)):
            return {"registered": True, "profile": profile, "modelId": backend.model_id, "unchanged": True}
    # A second copy of the same profile keeps the current active entry.
    for existing in installations:
        try:
            existing_profile = model_store.profile_of(Path(existing["installation"]))
        except (EngineError, KeyError, OSError, TypeError, ValueError):
            continue
        if existing_profile == profile:
            raise EngineError("profileAlreadyRegistered",
                              "Another copy of this model profile is already registered. Remove it first or choose to replace it.")
    if len(installations) >= MAX_INSTALLATIONS:
        raise EngineError("installationLimit",
                          f"The engine configuration holds up to {MAX_INSTALLATIONS} installations. Remove an unused entry first.")
    installations.append(entry)
    config["installations"] = installations
    serialized = json.dumps(config, ensure_ascii=False, allow_nan=False).encode("utf-8")
    if len(serialized) > MAX_CONFIG_BYTES:
        raise EngineError("configurationTooLarge",
                          "The engine configuration exceeds its size limit. Remove an unused entry first.")
    write_json(configuration, config)
    return {"registered": True, "profile": profile, "modelId": backend.model_id, "unchanged": False}


def verify_and_register(configuration, model_directory, receipt=None, state_directory=None,
                        token_reader=None):
    """Verify a linked model folder and register it with the engine in one
    operation (expansion plan A2, "Use existing files…" path). Matches the
    folder to a reviewed backend, verifies native packages against their
    manifest pins (reading gated digests live with the user's token), issues
    a verification receipt, and registers the receipt + directory pair with
    the desktop-owned configuration. A folder that fails any check is not
    registered and no receipt is written."""
    configuration = Path(configuration).absolute()
    model_directory = Path(model_directory).absolute()
    backend = backend_for_directory(model_directory)
    # For native packages, verify each component against the reviewed manifest
    # before issuing the first receipt. Gated files need the user's token to
    # read their digest live (ADR 0032); without it, verification fails closed.
    from sdcpp_backend import verify_package_manifest
    problems = verify_package_manifest(model_directory, backend, token_reader=token_reader)
    if problems:
        raise EngineError("packageMismatch",
                          "This folder does not match the reviewed package: " + "; ".join(problems))
    if receipt is None:
        state = Path(state_directory) if state_directory else default_state_directory()
        folder_key = hashlib.sha256(str(model_directory).encode()).hexdigest()[:16]
        receipt = state / "installs" / f"linked-{folder_key}.json"
    receipt = Path(receipt).absolute()
    record = model_store.verify(model_directory, receipt, profile=backend.profile)
    result = register_installation(configuration, receipt, model_directory)
    result["modelDigest"] = record["digest"]
    result["receipt"] = str(receipt)
    return result


def forget_directory(configuration, model_directory, state_directory=None):
    """Remove a linked folder's engine registration and its auto-generated
    receipt (expansion plan A2, "Forget location" path). Managed downloads
    keep their ledger-tracked receipt. The receipt is deleted only when its
    path exactly matches the deterministic path generated from the folder
    being forgotten — linked-{sha256(directory)[:16]}.json inside VisoLoom's
    private installs directory. Symbolic links are rejected at every step,
    matching receipt creation: a symlinked receipt, a symlinked installs
    directory, or a symlinked parent redirects nothing. Another folder's
    receipt, a user file, or a path outside private storage is never
    deleted. Model files are never deleted."""
    configuration = Path(configuration).absolute()
    model_directory = Path(model_directory).absolute()
    if not configuration.is_file():
        return {"forgotten": True, "unchanged": True}
    state = Path(state_directory).absolute() if state_directory else default_state_directory()
    installs_dir = state / "installs"
    # Reject symbolic links in the storage path, matching write_receipt.
    # Resolving first would follow a symlink and could redirect deletion
    # outside the private installs directory.
    if any(p.is_symlink() for p in [installs_dir, *installs_dir.parents]):
        raise EngineError("invalidStorage", "Receipt storage must not use symbolic links.")
    installs_dir = installs_dir.resolve()
    # The exact receipt path this folder would have been given by
    # verify_and_register. Only this path is eligible for deletion.
    folder_key = hashlib.sha256(str(model_directory).encode()).hexdigest()[:16]
    expected_receipt = installs_dir / f"linked-{folder_key}.json"
    private_directory(configuration.parent)
    with WorkerLock(configuration.parent, ".registration.lock"):
        config = json.loads(read_bytes(configuration, MAX_CONFIG_BYTES))
        if not isinstance(config, dict):
            raise EngineError("invalidStorage", "The engine configuration is unreadable.")
        installations = config.get("installations", [])
        if not isinstance(installations, list):
            raise EngineError("invalidStorage", "The engine configuration has an invalid installation list.")
        remaining = []
        removed_receipts = []
        for entry in installations:
            if entry.get("modelDirectory") == str(model_directory):
                receipt = entry.get("installation", "")
                receipt_path = Path(receipt).absolute()
                # Reject symbolic links before any resolution: a symlinked
                # receipt must never be followed to its target for deletion.
                if receipt_path.is_symlink() or any(
                        p.is_symlink() for p in receipt_path.parents):
                    continue
                # Delete only when the entry's receipt path is exactly the
                # path generated from this folder. Compare resolved paths
                # only after the symlink check above.
                try:
                    if receipt_path.resolve() == expected_receipt:
                        removed_receipts.append(expected_receipt)
                except OSError:
                    pass
                continue
            remaining.append(entry)
        if len(remaining) == len(installations):
            return {"forgotten": True, "unchanged": True}
        config["installations"] = remaining
        write_json(configuration, config)
    for receipt in removed_receipts:
        # Re-check for symlinks immediately before unlinking: the filesystem
        # may have changed since the configuration was read.
        if not receipt.is_symlink():
            receipt.unlink(missing_ok=True)
    return {"forgotten": True, "unchanged": False, "receiptsRemoved": len(removed_receipts)}


def unregister_installation(configuration, receipt):
    """Remove one installation entry from the desktop-owned configuration.
    Deregisters without deleting any files; unrelated entries are preserved.
    The OS lock covers the complete read-modify-write cycle."""
    configuration = Path(configuration).absolute()
    receipt = Path(receipt).absolute()
    if not configuration.is_file():
        return {"unregistered": True, "unchanged": True}
    private_directory(configuration.parent)
    with WorkerLock(configuration.parent, ".registration.lock"):
        config = json.loads(read_bytes(configuration, MAX_CONFIG_BYTES))
        if not isinstance(config, dict):
            raise EngineError("invalidStorage", "The engine configuration is unreadable.")
        installations = config.get("installations", [])
        if not isinstance(installations, list):
            raise EngineError("invalidStorage", "The engine configuration has an invalid installation list.")
        remaining = [entry for entry in installations
                     if entry.get("installation") != str(receipt)]
        if len(remaining) == len(installations):
            return {"unregistered": True, "unchanged": True}
        config["installations"] = remaining
        write_json(configuration, config)
        return {"unregistered": True, "unchanged": False}


def main():
    parser = argparse.ArgumentParser(description="VisoLoom managed-engine prototype (developer tool)")
    parser.add_argument("action", choices=["check", "edit", "status", "cancel", "recover", "verify-model", "installed-models", "register", "unregister", "verify-and-register", "forget-directory"])
    parser.add_argument("--model-directory", type=Path)
    parser.add_argument("--installation", type=Path)
    parser.add_argument("--state-directory", type=Path, default=default_state_directory())
    parser.add_argument("--steps", type=int)
    parser.add_argument("--job-id")
    parser.add_argument("--reference", type=Path)
    parser.add_argument("--prompt", type=Path)
    parser.add_argument("--configuration", type=Path)
    args = parser.parse_args()
    try:
        if args.action == "installed-models":
            if args.configuration is None:
                parser.error("installed-models requires --configuration")
            print(json.dumps(installed_models(args.configuration)))
            return 0
        if args.action == "register":
            if args.configuration is None or args.installation is None or args.model_directory is None:
                parser.error("register requires --configuration, --installation and --model-directory")
            print(json.dumps(register_installation(args.configuration, args.installation, args.model_directory)))
            return 0
        if args.action == "unregister":
            if args.configuration is None or args.installation is None:
                parser.error("unregister requires --configuration and --installation")
            print(json.dumps(unregister_installation(args.configuration, args.installation)))
            return 0
        if args.action == "verify-and-register":
            if args.configuration is None or args.model_directory is None:
                parser.error("verify-and-register requires --configuration and --model-directory")
            # The token reader reads one line from stdin, consumed lazily only
            # when a gated package component needs its digest read live.
            import model_install
            print(json.dumps(verify_and_register(
                args.configuration, args.model_directory,
                receipt=args.installation,
                state_directory=args.state_directory,
                token_reader=model_install._read_token)))
            return 0
        if args.action == "forget-directory":
            if args.configuration is None or args.model_directory is None:
                parser.error("forget-directory requires --configuration and --model-directory")
            print(json.dumps(forget_directory(args.configuration, args.model_directory,
                                              state_directory=args.state_directory)))
            return 0
        # Job control must work even if a model record has disappeared since launch.
        if args.action in {"status", "cancel", "recover"}:
            engine = Engine(args.state_directory)
            if args.action == "recover":
                with WorkerLock(engine.root):
                    engine.recover()
                result = {"recovered": True}
            else:
                result = getattr(engine, args.action)(args.job_id)
        elif args.action == "verify-model":
            if not args.installation or not args.model_directory:
                parser.error("verify-model requires --installation and --model-directory")
            backend = backend_for_directory(args.model_directory)
            # For a registered native package, compare each component to its
            # reviewed byte count and SHA-256 before issuing the first verified
            # receipt. A digest of whatever the folder contains cannot establish
            # the expected variant (expansion plan A1.4).
            from sdcpp_backend import verify_package_manifest
            problems = verify_package_manifest(args.model_directory, backend)
            if problems:
                raise EngineError("packageMismatch",
                                  "This folder does not match the reviewed package: " + "; ".join(problems))
            record = model_store.verify(args.model_directory, args.installation, profile=backend.profile)
            result = {"verified": True, "modelDigest": record["digest"], "acceptance": "unvalidated"}
        elif args.action == "check":
            result = select_backend(args.installation).check(args.model_directory)
        else:
            if not all([args.job_id, args.reference, args.prompt, args.model_directory]):
                parser.error("edit requires --job-id, --reference, --prompt and --model-directory")
            backend = select_backend(args.installation)
            engine = Engine(args.state_directory, backend, getattr(backend, "maximum_edit_seconds", 900))
            result = engine.edit(args.job_id, args.reference, args.prompt, args.model_directory, args.steps)
        print(json.dumps(result, ensure_ascii=False))
        return 1 if result.get("state") in {"failed", "cancelled"} or result.get("available") is False else 0
    except EngineError as exc:
        # The edit command's pre-flight errors stay on stdout with the "code"
        # key: ManagedEngine.EditAsync reads them from the result stream. All
        # other commands report errors on stderr with the "error" key, matching
        # model_install.py and the C# FailureFromReport bridge.
        if args.action == "edit":
            print(json.dumps({"code": exc.code, "message": exc.message}))
        else:
            print(json.dumps({"error": exc.code, "message": exc.message}), file=sys.stderr)
        return 1
    except (OSError, ValueError, TypeError):
        if args.action == "edit":
            print(json.dumps({"code": "invalidInput", "message": "Check the local files and private storage."}))
        else:
            print(json.dumps({"error": "invalidInput", "message": "Check the local files and private storage."}), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())

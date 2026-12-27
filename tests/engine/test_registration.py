"""Installation registration and capacity tests (expansion plan A2). Synthetic
entries and fixture receipts; no real weights, downloads or runner execution."""

import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "engine"))
from common import EngineError
from engine import (MAX_INSTALLATIONS, MAX_CONFIG_BYTES, installed_models,
                    register_installation, unregister_installation,
                    verify_and_register, forget_directory)
import engine
import model_install
import model_store
from mflux_backend import MfluxBackend
from sdcpp_backend import SdcppFlux2Backend, SdcppQwenEditNative


def _write_receipt(root, name, profile, directory):
    """Write a minimal valid receipt for a fixture directory."""
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "model.txt").write_text(f"fixture {name}")
    receipt = root / f"{name}.json"
    model_store.verify(directory, receipt, profile=profile)
    return receipt


class RegistrationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.config = self.root / "connection.json"

    def tearDown(self):
        self.temporary.cleanup()

    def test_register_adds_first_installation(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        result = register_installation(self.config, receipt, directory)
        self.assertTrue(result["registered"])
        self.assertFalse(result["unchanged"])
        self.assertEqual(MfluxBackend.model_id, result["modelId"])
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))
        self.assertEqual(str(receipt), config["installations"][0]["installation"])
        self.assertEqual(str(directory), config["installations"][0]["modelDirectory"])

    def test_repeated_registration_of_same_copy_is_success(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        register_installation(self.config, receipt, directory)
        result = register_installation(self.config, receipt, directory)
        self.assertTrue(result["registered"])
        self.assertTrue(result["unchanged"])
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))

    def test_second_copy_of_same_profile_is_refused(self):
        dir_a = self.root / "model-a"
        dir_b = self.root / "model-b"
        receipt_a = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, dir_a)
        receipt_b = _write_receipt(self.root, "receipt-b", MfluxBackend.profile, dir_b)
        register_installation(self.config, receipt_a, dir_a)
        with self.assertRaises(EngineError) as thrown:
            register_installation(self.config, receipt_b, dir_b)
        self.assertEqual("profileAlreadyRegistered", thrown.exception.code)
        # The original entry is untouched.
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))
        self.assertEqual(str(receipt_a), config["installations"][0]["installation"])

    def test_different_profiles_coexist(self):
        dir_a = self.root / "model-a"
        dir_b = self.root / "model-b"
        receipt_a = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, dir_a)
        receipt_b = _write_receipt(self.root, "receipt-b", SdcppFlux2Backend.profile, dir_b)
        register_installation(self.config, receipt_a, dir_a)
        register_installation(self.config, receipt_b, dir_b)
        config = json.loads(self.config.read_text())
        self.assertEqual(2, len(config["installations"]))

    def test_unregister_removes_only_the_named_entry(self):
        dir_a = self.root / "model-a"
        dir_b = self.root / "model-b"
        receipt_a = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, dir_a)
        receipt_b = _write_receipt(self.root, "receipt-b", SdcppFlux2Backend.profile, dir_b)
        register_installation(self.config, receipt_a, dir_a)
        register_installation(self.config, receipt_b, dir_b)
        result = unregister_installation(self.config, receipt_a)
        self.assertTrue(result["unregistered"])
        self.assertFalse(result["unchanged"])
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))
        self.assertEqual(str(receipt_b), config["installations"][0]["installation"])
        # Files are never deleted.
        self.assertTrue(dir_a.exists())
        self.assertTrue(receipt_a.exists())

    def test_unregister_absent_entry_is_noop(self):
        result = unregister_installation(self.config, self.root / "absent.json")
        self.assertTrue(result["unregistered"])
        self.assertTrue(result["unchanged"])

    def test_unregister_missing_config_is_noop(self):
        result = unregister_installation(self.root / "absent-config.json", self.root / "absent.json")
        self.assertTrue(result["unregistered"])

    def test_registration_preserves_python_and_script_paths(self):
        self.config.write_text(json.dumps({
            "python": "/usr/bin/python3",
            "script": "/opt/visoloom/engine.py",
            "installations": [],
        }))
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        register_installation(self.config, receipt, directory)
        config = json.loads(self.config.read_text())
        self.assertEqual("/usr/bin/python3", config["python"])
        self.assertEqual("/opt/visoloom/engine.py", config["script"])

    def test_registration_rejects_broken_receipt(self):
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        receipt = self.root / "broken.json"
        receipt.write_text("{not json}")
        with self.assertRaises(EngineError):
            register_installation(self.config, receipt, directory)
        self.assertFalse(self.config.exists())

    def test_registration_rejects_unknown_profile(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", "unknown-profile", directory)
        with self.assertRaises(EngineError) as thrown:
            register_installation(self.config, receipt, directory)
        self.assertEqual("unsupportedRuntime", thrown.exception.code)

    def test_registration_rejects_changed_files(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        (directory / "model.txt").write_text("changed after verification")
        with self.assertRaises(EngineError):
            register_installation(self.config, receipt, directory)

    def test_capacity_limit_is_32(self):
        self.assertEqual(32, MAX_INSTALLATIONS)
        self.assertEqual(65536, MAX_CONFIG_BYTES)

    def test_capacity_enforced_at_32(self):
        # Fill the configuration to capacity with synthetic entries, then
        # confirm the 33rd distinct profile is refused without eviction.
        entries = []
        for index in range(MAX_INSTALLATIONS):
            entries.append({"installation": str(self.root / f"r{index}.json"),
                            "modelDirectory": str(self.root / f"d{index}")})
        self.config.write_text(json.dumps({"installations": entries}))
        directory = self.root / "model-new"
        receipt = _write_receipt(self.root, "receipt-new", MfluxBackend.profile, directory)
        with self.assertRaises(EngineError) as thrown:
            register_installation(self.config, receipt, directory)
        self.assertEqual("installationLimit", thrown.exception.code)
        # No eviction: all 32 original entries remain.
        config = json.loads(self.config.read_text())
        self.assertEqual(MAX_INSTALLATIONS, len(config["installations"]))

    def test_installed_models_accepts_up_to_32_entries(self):
        # Build 32 valid fixture installations across two alternating profiles.
        entries = []
        expected_models = set()
        for index in range(MAX_INSTALLATIONS):
            profile = MfluxBackend.profile if index % 2 == 0 else SdcppFlux2Backend.profile
            directory = self.root / f"model-{index}"
            receipt = _write_receipt(self.root, f"receipt-{index}", profile, directory)
            entries.append({"installation": str(receipt), "modelDirectory": str(directory)})
            expected_models.add(MfluxBackend.model_id if index % 2 == 0 else SdcppFlux2Backend.model_id)
        self.config.write_text(json.dumps({"installations": entries}))
        models = installed_models(self.config)
        self.assertEqual(expected_models, set(models))

    def test_installed_models_rejects_33_entries(self):
        entries = [{"installation": str(self.root / f"r{i}.json"),
                    "modelDirectory": str(self.root / f"d{i}")} for i in range(33)]
        self.config.write_text(json.dumps({"installations": entries}))
        self.assertEqual([], installed_models(self.config))

    def test_installed_models_rejects_oversized_config(self):
        # A config beyond 64 KiB is refused rather than truncated.
        entries = [{"installation": str(self.root / ("r" + "x" * 2000 + str(i) + ".json")),
                    "modelDirectory": str(self.root / ("d" + "y" * 2000 + str(i)))} for i in range(32)]
        self.config.write_text(json.dumps({"installations": entries}))
        self.assertGreater(self.config.stat().st_size, MAX_CONFIG_BYTES)
        self.assertEqual([], installed_models(self.config))

    def test_registration_refuses_oversized_result(self):
        # Fill near capacity with long paths so the next entry would overflow.
        entries = []
        for index in range(MAX_INSTALLATIONS - 1):
            entries.append({"installation": str(self.root / ("r" + "x" * 1500 + str(index) + ".json")),
                            "modelDirectory": str(self.root / ("d" + "y" * 1500 + str(index)))})
        self.config.write_text(json.dumps({"installations": entries}))
        directory = self.root / "model-new"
        receipt = _write_receipt(self.root, "receipt-new", MfluxBackend.profile, directory)
        with self.assertRaises(EngineError) as thrown:
            register_installation(self.config, receipt, directory)
        # Either the existing config is too large to read (inputTooLarge) or
        # the serialized result would overflow (configurationTooLarge) or the
        # entry count is at capacity (installationLimit). All fail closed.
        self.assertIn(thrown.exception.code,
                      {"configurationTooLarge", "installationLimit", "inputTooLarge"})

    def test_registration_under_lock_preserves_concurrent_writer(self):
        # Simulate a concurrent writer: read-modify-write must see latest state.
        dir_a = self.root / "model-a"
        receipt_a = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, dir_a)
        register_installation(self.config, receipt_a, dir_a)
        # Another process adds an entry between our read and write.
        dir_b = self.root / "model-b"
        receipt_b = _write_receipt(self.root, "receipt-b", SdcppFlux2Backend.profile, dir_b)
        config = json.loads(self.config.read_text())
        config["installations"].append({"installation": str(receipt_b), "modelDirectory": str(dir_b)})
        self.config.write_text(json.dumps(config))
        # A third registration must preserve both existing entries.
        dir_c = self.root / "model-c"
        receipt_c = _write_receipt(self.root, "receipt-c", SdcppQwenEditNative.profile, dir_c)
        register_installation(self.config, receipt_c, dir_c)
        config = json.loads(self.config.read_text())
        self.assertEqual(3, len(config["installations"]))

    def test_registration_lock_file_is_created(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        register_installation(self.config, receipt, directory)
        self.assertTrue((self.root / ".registration.lock").exists())

    def test_unregister_uses_the_same_lock(self):
        directory = self.root / "model-a"
        receipt = _write_receipt(self.root, "receipt-a", MfluxBackend.profile, directory)
        register_installation(self.config, receipt, directory)
        unregister_installation(self.config, receipt)
        self.assertTrue((self.root / ".registration.lock").exists())


class VerifyAndRegisterTests(unittest.TestCase):
    """The Use existing files… path: verify a linked folder and register it
    with the engine in one operation (expansion plan A2, fix 1)."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.config = self.root / "connection.json"
        self.state = self.root / "state"
        self.state.mkdir()

    def tearDown(self):
        self.temporary.cleanup()

    def _write_native_package(self, backend, name="pkg"):
        folder = self.root / name
        folder.mkdir()
        for filename in backend.PACKAGE_FILES:
            (folder / filename).write_bytes(b"fixture-" + filename.encode())
        return folder

    def test_verify_and_register_native_package(self):
        folder = self._write_native_package(SdcppFlux2Backend)
        # Inject a matching test manifest so verification passes.
        import hashlib
        files = []
        for filename in SdcppFlux2Backend.PACKAGE_FILES:
            data = (folder / filename).read_bytes()
            files.append({"name": filename,
                          "url": f"https://huggingface.co/fixture/resolve/rev/{filename}",
                          "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        model_install.PACKAGES["test-verify-reg"] = {
            "id": "test-verify-reg", "display": "Fixture", "profile": SdcppFlux2Backend.profile,
            "purpose": "Fixture.", "terms": {"licence": "Apache-2.0", "files": []},
            "files": files,
        }
        try:
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", "test-verify-reg"):
                result = verify_and_register(self.config, folder, state_directory=self.state)
            self.assertTrue(result["registered"])
            self.assertEqual(SdcppFlux2Backend.model_id, result["modelId"])
            self.assertIn("receipt", result)
            self.assertTrue(Path(result["receipt"]).is_file())
            # The configuration now lists the installation.
            config = json.loads(self.config.read_text())
            self.assertEqual(1, len(config["installations"]))
            self.assertEqual(str(folder), config["installations"][0]["modelDirectory"])
        finally:
            model_install.PACKAGES.pop("test-verify-reg", None)

    def test_verify_and_register_rejects_altered_file(self):
        folder = self._write_native_package(SdcppFlux2Backend)
        import hashlib
        files = []
        for filename in SdcppFlux2Backend.PACKAGE_FILES:
            data = (folder / filename).read_bytes()
            files.append({"name": filename,
                          "url": f"https://huggingface.co/fixture/resolve/rev/{filename}",
                          "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        model_install.PACKAGES["test-verify-altered"] = {
            "id": "test-verify-altered", "display": "Fixture", "profile": SdcppFlux2Backend.profile,
            "purpose": "Fixture.", "terms": {"licence": "Apache-2.0", "files": []},
            "files": files,
        }
        try:
            # Alter one byte after writing the manifest.
            target = folder / SdcppFlux2Backend.PACKAGE_FILES[0]
            data = bytearray(target.read_bytes())
            data[0] ^= 0xFF
            target.write_bytes(bytes(data))
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", "test-verify-altered"):
                with self.assertRaises(EngineError) as thrown:
                    verify_and_register(self.config, folder, state_directory=self.state)
            self.assertEqual("packageMismatch", thrown.exception.code)
            # No receipt and no registration on failure.
            self.assertFalse(self.config.exists())
        finally:
            model_install.PACKAGES.pop("test-verify-altered", None)

    def test_verify_and_register_rejects_unknown_folder(self):
        folder = self.root / "unknown"
        folder.mkdir()
        (folder / "random.gguf").write_bytes(b"fixture")
        with self.assertRaises(EngineError) as thrown:
            verify_and_register(self.config, folder, state_directory=self.state)
        self.assertEqual("unknownModel", thrown.exception.code)
        self.assertFalse(self.config.exists())

    def test_verify_and_register_rejects_ambiguous_folder(self):
        folder = self.root / "mixed"
        folder.mkdir()
        for backend in (SdcppFlux2Backend, SdcppQwenEditNative):
            for filename in backend.PACKAGE_FILES:
                (folder / filename).write_bytes(b"fixture")
        with self.assertRaises(EngineError) as thrown:
            verify_and_register(self.config, folder, state_directory=self.state)
        self.assertEqual("ambiguousModel", thrown.exception.code)
        self.assertFalse(self.config.exists())

    def test_verify_and_register_uses_deterministic_receipt_path(self):
        folder = self._write_native_package(SdcppFlux2Backend)
        import hashlib
        files = []
        for filename in SdcppFlux2Backend.PACKAGE_FILES:
            data = (folder / filename).read_bytes()
            files.append({"name": filename,
                          "url": f"https://huggingface.co/fixture/resolve/rev/{filename}",
                          "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        model_install.PACKAGES["test-verify-deterministic"] = {
            "id": "test-verify-deterministic", "display": "Fixture",
            "profile": SdcppFlux2Backend.profile,
            "purpose": "Fixture.", "terms": {"licence": "Apache-2.0", "files": []},
            "files": files,
        }
        try:
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", "test-verify-deterministic"):
                result = verify_and_register(self.config, folder, state_directory=self.state)
            receipt_path = Path(result["receipt"])
            self.assertTrue(receipt_path.name.startswith("linked-"))
            self.assertEqual(self.state / "installs", receipt_path.parent)
        finally:
            model_install.PACKAGES.pop("test-verify-deterministic", None)


class ForgetDirectoryTests(unittest.TestCase):
    """Forget location removes the engine registration and linked receipt
    without deleting model files (expansion plan A2, issue 3). The receipt
    is deleted only when its path exactly matches the deterministic path
    generated from the folder being forgotten."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.config = self.root / "connection.json"
        self.state = self.root / "state"
        self.state.mkdir()

    def tearDown(self):
        self.temporary.cleanup()

    def _expected_receipt(self, directory):
        """The exact receipt path verify_and_register generates for a folder."""
        import hashlib
        key = hashlib.sha256(str(directory).encode()).hexdigest()[:16]
        return self.state / "installs" / f"linked-{key}.json"

    def test_forget_removes_linked_registration_and_receipt(self):
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        linked_receipt = self._expected_receipt(directory)
        linked_receipt.parent.mkdir(parents=True)
        model_store.verify(directory, linked_receipt, profile=MfluxBackend.profile)
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(linked_receipt),
                               "modelDirectory": str(directory)}],
        }))
        result = forget_directory(self.config, directory, state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertFalse(result["unchanged"])
        self.assertEqual(int(os.unlink in os.supports_dir_fd), result["receiptsRemoved"])
        config = json.loads(self.config.read_text())
        self.assertEqual(0, len(config["installations"]))
        self.assertEqual(os.unlink not in os.supports_dir_fd, linked_receipt.exists())
        self.assertTrue(directory.exists())
        self.assertTrue((directory / "model.txt").exists())

    def test_forget_keeps_managed_download_receipt(self):
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        # A managed download receipt does not match the linked-{hash} pattern.
        managed_receipt = self.state / "installs" / "flux2-klein-4b-gguf.json"
        managed_receipt.parent.mkdir(parents=True)
        model_store.verify(directory, managed_receipt, profile=MfluxBackend.profile)
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(managed_receipt),
                               "modelDirectory": str(directory)}],
        }))
        result = forget_directory(self.config, directory, state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertFalse(result["unchanged"])
        self.assertEqual(0, result["receiptsRemoved"])
        config = json.loads(self.config.read_text())
        self.assertEqual(0, len(config["installations"]))
        self.assertTrue(managed_receipt.exists())

    def test_forget_preserves_unrelated_entries(self):
        dir_a = self.root / "model-a"
        dir_b = self.root / "model-b"
        for d in (dir_a, dir_b):
            d.mkdir()
            (d / "model.txt").write_text("fixture")
        receipt_a = self._expected_receipt(dir_a)
        receipt_b = self._expected_receipt(dir_b)
        receipt_a.parent.mkdir(parents=True)
        model_store.verify(dir_a, receipt_a, profile=MfluxBackend.profile)
        model_store.verify(dir_b, receipt_b, profile=SdcppFlux2Backend.profile)
        self.config.write_text(json.dumps({
            "installations": [
                {"installation": str(receipt_a), "modelDirectory": str(dir_a)},
                {"installation": str(receipt_b), "modelDirectory": str(dir_b)},
            ],
        }))
        forget_directory(self.config, dir_a, state_directory=self.state)
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))
        self.assertEqual(str(dir_b), config["installations"][0]["modelDirectory"])
        self.assertEqual(os.unlink not in os.supports_dir_fd, receipt_a.exists())
        self.assertTrue(receipt_b.exists())

    def test_forget_absent_directory_is_noop(self):
        self.config.write_text(json.dumps({"installations": []}))
        result = forget_directory(self.config, self.root / "absent", state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertTrue(result["unchanged"])

    def test_forget_missing_config_is_noop(self):
        result = forget_directory(self.root / "absent.json", self.root / "model",
                                  state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertTrue(result["unchanged"])

    def test_forget_never_deletes_non_receipt_files_with_linked_prefix(self):
        """A user file named linked-reference.txt must not be deleted even if
        it is referenced by the configuration."""
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        user_file = self.root / "linked-reference.txt"
        user_file.write_text("important user data")
        wrong_length = self.state / "installs" / "linked-abc.json"
        wrong_length.parent.mkdir(parents=True)
        wrong_length.write_text("not a generated receipt")
        outside = self.root / "linked-0123456789abcdef.json"
        outside.write_text("outside private storage")
        self.config.write_text(json.dumps({
            "installations": [
                {"installation": str(user_file), "modelDirectory": str(directory)},
                {"installation": str(wrong_length), "modelDirectory": str(directory)},
                {"installation": str(outside), "modelDirectory": str(directory)},
            ],
        }))
        result = forget_directory(self.config, directory, state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertEqual(0, result["receiptsRemoved"])
        self.assertTrue(user_file.exists())
        self.assertTrue(wrong_length.exists())
        self.assertTrue(outside.exists())
        config = json.loads(self.config.read_text())
        self.assertEqual(0, len(config["installations"]))

    def test_forget_does_not_delete_another_folders_receipt(self):
        """Issue 2: the entry for folder A references folder B's receipt path.
        Forgetting folder A must not delete folder B's receipt — the deletion
        compares against the exact path generated from folder A."""
        dir_a = self.root / "model-a"
        dir_b = self.root / "model-b"
        for d in (dir_a, dir_b):
            d.mkdir()
            (d / "model.txt").write_text("fixture")
        receipt_b = self._expected_receipt(dir_b)
        receipt_b.parent.mkdir(parents=True)
        model_store.verify(dir_b, receipt_b, profile=MfluxBackend.profile)
        # Folder A's entry mistakenly references folder B's receipt path.
        self.config.write_text(json.dumps({
            "installations": [
                {"installation": str(receipt_b), "modelDirectory": str(dir_a)},
                {"installation": str(receipt_b), "modelDirectory": str(dir_b)},
            ],
        }))
        result = forget_directory(self.config, dir_a, state_directory=self.state)
        self.assertTrue(result["forgotten"])
        self.assertEqual(0, result["receiptsRemoved"])
        # Folder B's receipt survives; folder A's entry is removed.
        self.assertTrue(receipt_b.exists())
        config = json.loads(self.config.read_text())
        self.assertEqual(1, len(config["installations"]))
        self.assertEqual(str(dir_b), config["installations"][0]["modelDirectory"])

    def test_forget_deletes_only_exact_generated_receipt_in_installs_dir(self):
        """The exact linked-{sha256(dir)[:16]}.json inside the private installs
        directory is removed; near-miss names are preserved."""
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        installs = self.state / "installs"
        installs.mkdir(parents=True)
        generated = self._expected_receipt(directory)
        model_store.verify(directory, generated, profile=MfluxBackend.profile)
        # Near-miss: same pattern but different hash (another folder's receipt).
        other = installs / "linked-ffffffffffffffff.json"
        other.write_text("another folder's receipt")
        # Near-miss: non-hex character.
        non_hex = installs / "linked-0123456789abcdeg.json"
        non_hex.write_text("not generated")
        self.config.write_text(json.dumps({
            "installations": [
                {"installation": str(generated), "modelDirectory": str(directory)},
                {"installation": str(other), "modelDirectory": str(directory)},
                {"installation": str(non_hex), "modelDirectory": str(directory)},
            ],
        }))
        result = forget_directory(self.config, directory, state_directory=self.state)
        self.assertEqual(int(os.unlink in os.supports_dir_fd), result["receiptsRemoved"])
        self.assertEqual(os.unlink not in os.supports_dir_fd, generated.exists())
        self.assertTrue(other.exists())
        self.assertTrue(non_hex.exists())

    @unittest.skipIf(os.name == "nt", "Symlink creation requires Windows developer privileges")
    def test_forget_rejects_symlinked_receipt(self):
        """Issue 2: a symlinked receipt must not be followed for deletion.
        The symlink and its target both survive."""
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        installs = self.state / "installs"
        installs.mkdir(parents=True)
        # A target file outside the installs directory.
        target = self.root / "precious-data.json"
        target.write_text("do not delete")
        # A symlink at the expected receipt path pointing to the target.
        expected = self._expected_receipt(directory)
        expected.symlink_to(target)
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(expected),
                               "modelDirectory": str(directory)}],
        }))
        result = forget_directory(self.config, directory, state_directory=self.state)
        # The registration is removed but nothing is deleted.
        self.assertTrue(result["forgotten"])
        self.assertEqual(0, result["receiptsRemoved"])
        self.assertTrue(target.exists())
        self.assertTrue(expected.is_symlink())

    @unittest.skipIf(os.name == "nt", "Symlink creation requires Windows developer privileges")
    def test_forget_rejects_symlinked_installs_directory(self):
        """A symlinked installs directory causes the whole operation to fail
        closed rather than resolving through the link."""
        directory = self.root / "model-a"
        directory.mkdir()
        (directory / "model.txt").write_text("fixture")
        real_installs = self.root / "real-installs"
        real_installs.mkdir()
        linked_installs = self.state / "installs"
        linked_installs.symlink_to(real_installs, target_is_directory=True)
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(real_installs / "linked-0123456789abcdef.json"),
                               "modelDirectory": str(directory)}],
        }))
        with self.assertRaises(EngineError) as thrown:
            forget_directory(self.config, directory, state_directory=self.state)
        self.assertEqual("invalidStorage", thrown.exception.code)


    @unittest.skipUnless(os.unlink in os.supports_dir_fd, "Directory-relative unlink is unavailable")
    def test_forget_keeps_files_in_replacement_storage_directory(self):
        directory = self.root / "model-a"
        receipt = self._expected_receipt(directory)
        receipt.parent.mkdir(parents=True)
        receipt.write_text("original receipt")
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(receipt), "modelDirectory": str(directory)}],
        }))
        moved = self.root / "moved-installs"
        write_config = engine.write_json

        def replace_installs(path, value):
            write_config(path, value)
            receipt.parent.rename(moved)
            receipt.parent.mkdir()
            receipt.write_text("replacement directory contents")

        with patch("engine.write_json", side_effect=replace_installs):
            report = forget_directory(self.config, directory, state_directory=self.state)
        self.assertEqual(1, report["receiptsRemoved"])
        self.assertFalse((moved / receipt.name).exists())
        self.assertEqual("replacement directory contents", receipt.read_text())
        self.assertEqual([], json.loads(self.config.read_text())["installations"])

    def test_forget_deregisters_without_directory_relative_unlink(self):
        directory = self.root / "model-a"
        receipt = self._expected_receipt(directory)
        receipt.parent.mkdir(parents=True)
        receipt.write_text("original receipt")
        self.config.write_text(json.dumps({
            "installations": [{"installation": str(receipt), "modelDirectory": str(directory)}],
        }))
        with patch.object(os, "supports_dir_fd", set()):
            report = forget_directory(self.config, directory, state_directory=self.state)
        self.assertEqual(0, report["receiptsRemoved"])
        self.assertTrue(receipt.exists())
        self.assertEqual([], json.loads(self.config.read_text())["installations"])


class ErrorStreamTests(unittest.TestCase):
    """Issue 4: engine.py reports errors on stderr with the "error" key for
    bridge commands, matching model_install.py and the C# FailureFromReport.
    The edit command keeps its stdout+"code" protocol for ManagedEngine."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def _run_cli(self, *args):
        import subprocess
        engine_path = Path(__file__).resolve().parents[2] / "engine" / "engine.py"
        return subprocess.run(
            [sys.executable, "-I", str(engine_path), *args],
            capture_output=True, text=True, timeout=15)

    def test_register_error_goes_to_stderr_with_error_key(self):
        result = self._run_cli("register",
                               "--configuration", str(self.root / "config.json"),
                               "--installation", str(self.root / "absent.json"),
                               "--model-directory", str(self.root))
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout.strip())
        error = json.loads(result.stderr.strip())
        self.assertIn("error", error)
        self.assertIn("message", error)
        self.assertNotIn("code", error)

    def test_verify_and_register_error_goes_to_stderr(self):
        folder = self.root / "unknown"
        folder.mkdir()
        (folder / "random.gguf").write_bytes(b"fixture")
        result = self._run_cli("verify-and-register",
                               "--configuration", str(self.root / "config.json"),
                               "--model-directory", str(folder),
                               "--state-directory", str(self.root / "state"))
        self.assertEqual(1, result.returncode)
        error = json.loads(result.stderr.strip())
        self.assertEqual("unknownModel", error["error"])
        self.assertIn("message", error)

    def test_forget_directory_error_goes_to_stderr(self):
        # A malformed config triggers an EngineError on the forget path.
        config = self.root / "config.json"
        config.write_text('{"installations": "not-a-list"}')
        folder = self.root / "model"
        folder.mkdir()
        result = self._run_cli("forget-directory",
                               "--configuration", str(config),
                               "--model-directory", str(folder))
        self.assertEqual(1, result.returncode)
        error = json.loads(result.stderr.strip())
        self.assertIn("error", error)


if __name__ == "__main__":
    unittest.main()

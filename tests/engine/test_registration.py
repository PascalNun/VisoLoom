"""Installation registration and capacity tests (expansion plan A2). Synthetic
entries and fixture receipts; no real weights, downloads or runner execution."""

import json
import os
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "engine"))
from common import EngineError
from engine import (MAX_INSTALLATIONS, MAX_CONFIG_BYTES, installed_models,
                    register_installation, unregister_installation)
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


if __name__ == "__main__":
    unittest.main()

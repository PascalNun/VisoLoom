"""Unified native-package matcher fixtures (expansion plan A1). Tiny authored
files stand in for weights; no ML imports, downloads or real checkpoints."""

import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "engine"))
from common import EngineError
from sdcpp_backend import (PACKAGE_BACKENDS, SdcppBackend, SdcppFlux2Backend,
                           SdcppQwenEditNative, SdcppLladaEditNative,
                           SdcppQwenImage21Native, SdcppQwenImage21TurboNative,
                           SdcppIdeogram46DevNative, match_native_layout, backend_for_profile,
                           verify_package_manifest, recipe_for_request)
import model_install
import model_library
import model_store


def _write_package(root, backend):
    """Create a folder fixture with the backend's exact package files."""
    folder = root / backend.PACKAGE_ID if hasattr(backend, "PACKAGE_ID") else root / "prototype"
    folder.mkdir(parents=True, exist_ok=True)
    for name in backend.PACKAGE_FILES:
        (folder / name).write_bytes(b"fixture-" + name.encode())
    return folder


def _file_set(folder):
    return {p.relative_to(folder).as_posix() for p in folder.rglob("*") if p.is_file()}


class MatchNativeLayoutTests(unittest.TestCase):
    """The one bounded matcher resolves every reviewed layout consistently."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def test_every_reviewed_layout_resolves_to_its_own_profile(self):
        for backend in (SdcppBackend, *PACKAGE_BACKENDS):
            with self.subTest(profile=backend.profile):
                folder = _write_package(self.root, backend)
                result = match_native_layout(_file_set(folder))
                self.assertEqual("exact", result["status"])
                self.assertEqual(backend.profile, result["profile"])
                self.assertIs(backend, result["backend"])

    def test_profile_ids_are_stable_and_unique(self):
        profiles = [b.profile for b in (SdcppBackend, *PACKAGE_BACKENDS)]
        self.assertEqual(len(profiles), len(set(profiles)))
        for profile in profiles:
            self.assertIsNotNone(backend_for_profile(profile))
        self.assertIsNone(backend_for_profile("nonexistent-profile"))

    def test_incomplete_package_reports_missing_roles(self):
        folder = _write_package(self.root, SdcppQwenEditNative)
        # Remove the vision projector (role llm_vision, index 2)
        projector = SdcppQwenEditNative.PACKAGE_FILES[SdcppQwenEditNative.ROLES["llm_vision"]]
        (folder / projector).unlink()
        result = match_native_layout(_file_set(folder))
        self.assertEqual("incomplete", result["status"])
        self.assertIn(SdcppQwenEditNative.profile, result["candidates"])
        self.assertIn("llm_vision", result["candidates"][SdcppQwenEditNative.profile])

    def test_missing_vae_is_distinguished_from_missing_projector(self):
        folder = _write_package(self.root, SdcppQwenEditNative)
        vae = SdcppQwenEditNative.PACKAGE_FILES[SdcppQwenEditNative.ROLES["vae"]]
        (folder / vae).unlink()
        result = match_native_layout(_file_set(folder))
        self.assertEqual("incomplete", result["status"])
        missing = result["candidates"][SdcppQwenEditNative.profile]
        self.assertIn("vae", missing)
        self.assertNotIn("llm_vision", missing)

    def test_transformer_is_always_first_position(self):
        for backend in (SdcppBackend, *PACKAGE_BACKENDS):
            with self.subTest(profile=backend.profile):
                folder = _write_package(self.root, backend)
                transformer = backend.PACKAGE_FILES[0]
                (folder / transformer).unlink()
                result = match_native_layout(_file_set(folder))
                self.assertEqual("incomplete", result["status"])
                missing = result["candidates"][backend.profile]
                self.assertIn("transformer", missing)

    def test_renamed_file_fails_match(self):
        folder = _write_package(self.root, SdcppQwenEditNative)
        original = SdcppQwenEditNative.PACKAGE_FILES[0]
        (folder / original).rename(folder / "renamed-transformer.gguf")
        result = match_native_layout(_file_set(folder))
        self.assertNotEqual("exact", result["status"])

    def test_mixed_directory_with_two_complete_packages_is_ambiguous(self):
        # Two complete packages in one folder must not resolve arbitrarily.
        folder = self.root / "mixed"
        folder.mkdir()
        for backend in (SdcppFlux2Backend, SdcppQwenEditNative):
            for name in backend.PACKAGE_FILES:
                (folder / name).write_bytes(b"fixture-" + name.encode())
        result = match_native_layout(_file_set(folder))
        self.assertEqual("ambiguous", result["status"])
        self.assertIn(SdcppFlux2Backend.profile, result["candidates"])
        self.assertIn(SdcppQwenEditNative.profile, result["candidates"])

    def test_empty_folder_matches_nothing(self):
        result = match_native_layout(set())
        self.assertEqual("none", result["status"])

    def test_legacy_flux3_ae_distinct_from_managed_ae(self):
        # The legacy prototype uses flux2_ae.safetensors; the managed FLUX.3
        # package uses ae.safetensors. They must not cross-match.
        from sdcpp_backend import SdcppFlux3KleinNative, PACKAGE_FILES
        self.assertIn("flux2_ae.safetensors", PACKAGE_FILES)
        managed_files = SdcppFlux3KleinNative.PACKAGE_FILES
        self.assertIn("ae.safetensors", managed_files)
        self.assertNotIn("flux2_ae.safetensors", managed_files)
        # A folder with the managed FLUX.3 package must not match the prototype
        folder = _write_package(self.root, SdcppFlux3KleinNative)
        result = match_native_layout(_file_set(folder))
        self.assertEqual("exact", result["status"])
        self.assertEqual(SdcppFlux3KleinNative.profile, result["profile"])
        self.assertNotEqual(SdcppBackend.profile, result["profile"])

    def test_llada_tokenizer_and_connectors_roles(self):
        folder = _write_package(self.root, SdcppLladaEditNative)
        # Remove the tokenizer (role tokenizer)
        tokenizer = SdcppLladaEditNative.PACKAGE_FILES[SdcppLladaEditNative.ROLES["tokenizer"]]
        (folder / tokenizer).unlink()
        result = match_native_layout(_file_set(folder))
        self.assertEqual("incomplete", result["status"])
        missing = result["candidates"][SdcppLladaEditNative.profile]
        self.assertIn("tokenizer", missing)


class ManifestVerificationTests(unittest.TestCase):
    """A1.4: each component is compared to its reviewed byte count and SHA-256
    before a first verified receipt is issued."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def _write_manifest_fixture(self, backend, package_id):
        """Inject a tiny test manifest and write matching fixture files."""
        files = []
        folder = self.root / package_id
        folder.mkdir()
        for index, name in enumerate(backend.PACKAGE_FILES):
            data = bytes([index + 1]) * (16 + index * 8)
            (folder / name).write_bytes(data)
            files.append({"name": name, "url": f"https://huggingface.co/fixture/resolve/rev/{name}",
                          "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
        manifest = {"id": package_id, "display": "Fixture", "profile": backend.profile,
                    "purpose": "Fixture.", "terms": {"licence": "Apache-2.0", "files": []},
                    "files": files}
        return folder, manifest

    def test_matching_manifest_passes(self):
        package_id = "test-manifest-flux2"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        model_install.PACKAGES[package_id] = manifest
        try:
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id):
                problems = verify_package_manifest(folder, SdcppFlux2Backend)
            self.assertEqual([], problems)
        finally:
            model_install.PACKAGES.pop(package_id, None)

    def test_altered_file_fails_manifest(self):
        package_id = "test-manifest-altered"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        model_install.PACKAGES[package_id] = manifest
        try:
            # Alter one byte in the transformer
            transformer = folder / SdcppFlux2Backend.PACKAGE_FILES[0]
            data = bytearray(transformer.read_bytes())
            data[0] ^= 0xFF
            transformer.write_bytes(bytes(data))
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id):
                problems = verify_package_manifest(folder, SdcppFlux2Backend)
            self.assertTrue(any("SHA-256" in p for p in problems))
        finally:
            model_install.PACKAGES.pop(package_id, None)

    def test_wrong_size_fails_manifest(self):
        package_id = "test-manifest-size"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        model_install.PACKAGES[package_id] = manifest
        try:
            transformer = folder / SdcppFlux2Backend.PACKAGE_FILES[0]
            transformer.write_bytes(b"x" * 999999)
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id):
                problems = verify_package_manifest(folder, SdcppFlux2Backend)
            self.assertTrue(any("bytes" in p for p in problems))
        finally:
            model_install.PACKAGES.pop(package_id, None)

    def test_missing_file_fails_manifest(self):
        package_id = "test-manifest-missing"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        model_install.PACKAGES[package_id] = manifest
        try:
            (folder / SdcppFlux2Backend.PACKAGE_FILES[1]).unlink()
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id):
                problems = verify_package_manifest(folder, SdcppFlux2Backend)
            self.assertTrue(any("missing" in p for p in problems))
        finally:
            model_install.PACKAGES.pop(package_id, None)

    def test_legacy_prototype_skips_manifest_check(self):
        # The legacy SdcppBackend has no PACKAGE_ID and no installer manifest.
        folder = _write_package(self.root, SdcppBackend)
        problems = verify_package_manifest(folder, SdcppBackend)
        self.assertEqual([], problems)

    def test_gated_file_without_token_reader_fails_closed(self):
        package_id = "test-manifest-gated"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        # Mark one file as authenticated (gated): no sha256 ships (ADR 0032)
        manifest["files"][0].pop("sha256")
        manifest["files"][0]["authenticated"] = True
        model_install.PACKAGES[package_id] = manifest
        try:
            # Without a token reader, a gated component is reported as
            # unverifiable rather than silently accepted by size alone.
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id):
                problems = verify_package_manifest(folder, SdcppFlux2Backend)
            self.assertTrue(any("gated file" in p for p in problems))
        finally:
            model_install.PACKAGES.pop(package_id, None)

    def test_gated_file_with_token_reader_verifies_digest_live(self):
        package_id = "test-manifest-gated-token"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        manifest["files"][0].pop("sha256")
        manifest["files"][0]["authenticated"] = True
        model_install.PACKAGES[package_id] = manifest
        try:
            # The token reader is called and the digest is read live from the
            # publisher's tree, same as the download path (ADR 0032).
            import hashlib as hl
            expected_digest = hl.sha256((folder / SdcppFlux2Backend.PACKAGE_FILES[0]).read_bytes()).hexdigest()
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id), \
                 patch.object(model_install, "_reader_digest", return_value=expected_digest):
                problems = verify_package_manifest(
                    folder, SdcppFlux2Backend,
                    token_reader=lambda: "hf-fixture-token-0123456789",
                    allow_hosts=("127.0.0.1", "huggingface.co"))
            self.assertEqual([], problems)
        finally:
            model_install.PACKAGES.pop(package_id, None)


    def test_multiple_gated_files_share_one_token_reader(self):
        package_id = "test-manifest-gated-token-multiple"
        folder, manifest = self._write_manifest_fixture(SdcppFlux2Backend, package_id)
        for file in manifest["files"][:2]:
            file.pop("sha256")
            file["authenticated"] = True
        model_install.PACKAGES[package_id] = manifest
        reads = []
        def reader():
            reads.append(1)
            return "hf-fixture-token-0123456789"
        def live_digest(file, headers, allow_hosts):
            return hashlib.sha256((folder / file["name"]).read_bytes()).hexdigest()
        try:
            with patch.object(SdcppFlux2Backend, "PACKAGE_ID", package_id), \
                 patch.object(model_install, "_reader_digest", side_effect=live_digest):
                problems = verify_package_manifest(folder, SdcppFlux2Backend, token_reader=reader)
            self.assertEqual([], problems)
            self.assertEqual([1], reads)
        finally:
            model_install.PACKAGES.pop(package_id, None)


class Ideogram46DevTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def test_package_definition_and_publisher_gates(self):
        record = model_install.PACKAGES["ideogram-4-6-dev-sdcpp"]
        self.assertFalse(record.get("localOnly"))
        self.assertEqual("sdcpp-75c49f8-ideogram-4-6-dev", record["profile"])
        self.assertEqual(14952213398, sum(file["bytes"] for file in record["files"]))
        self.assertEqual(["ideogram_4.6_int8_convrot.safetensors",
                          "Qwen3VL-8B-Instruct-Q4_K_M.gguf", "flux2-vae.safetensors"],
                         [file["name"] for file in record["files"]])
        self.assertEqual([True, False, True], [file.get("authenticated", False) for file in record["files"]])
        for file in (record["files"][0], record["files"][2]):
            self.assertNotIn("sha256", file)
        self.assertEqual("67d1659bfe71b89d50b45a4ad1a9e5b997e5bb16ce5da66a6a6167abd569e9e2",
                         record["files"][1]["sha256"])
        summary = {row["id"]: row for row in model_install.packages()}
        self.assertTrue(summary[record["id"]]["requiresToken"])

    def test_backend_identity_and_frozen_recipe(self):
        backend = SdcppIdeogram46DevNative
        self.assertEqual("75c49f8", backend.runner_commit)
        self.assertEqual("ideogram-4-6-dev-native", backend.model_id)
        self.assertEqual("sdcpp-75c49f8-ideogram-4-6-dev", backend.profile)
        self.assertEqual("sdcpp-75c49f8-ideogram-4-6-dev-native-1", backend.identifier)
        self.assertEqual({"llm": 1, "vae": 2}, backend.ROLES)
        self.assertEqual(12, backend.parameters["steps"])
        self.assertEqual(1.0, backend.parameters["cfgScale"])
        self.assertEqual("euler", backend.parameters["samplingMethod"])
        self.assertEqual("logit_normal", backend.parameters["scheduler"])
        self.assertEqual("ideogram4_6", backend.parameters["referencePreset"])
        self.assertEqual(("--scheduler", "logit_normal"), backend.EXTRA_RUNNER_FLAGS)
        self.assertEqual((1, 60), backend.STEP_BOUNDS)
        self.assertEqual(20 * 1024**3, backend.maximum_resident_bytes)

    def test_command_uses_vae_reference_and_explicit_scheduler(self):
        folder = _write_package(self.root, SdcppIdeogram46DevNative)
        runner = self.root / "sd-cli"
        flags = [str(item) for item in SdcppIdeogram46DevNative.runner_command(
            runner, folder, self.root / "job", 512, 448, dict(SdcppIdeogram46DevNative.parameters))]
        self.assertEqual(str(folder / SdcppIdeogram46DevNative.PACKAGE_FILES[0]),
                         flags[flags.index("--diffusion-model") + 1])
        self.assertEqual(str(folder / SdcppIdeogram46DevNative.PACKAGE_FILES[1]),
                         flags[flags.index("--llm") + 1])
        self.assertEqual(str(folder / SdcppIdeogram46DevNative.PACKAGE_FILES[2]),
                         flags[flags.index("--vae") + 1])
        self.assertNotIn("--llm_vision", flags)
        self.assertEqual("logit_normal", flags[flags.index("--scheduler") + 1])
        self.assertEqual("12", flags[flags.index("--steps") + 1])

    def test_matcher_and_profile_routing_use_the_new_identity(self):
        folder = _write_package(self.root, SdcppIdeogram46DevNative)
        result = match_native_layout(_file_set(folder))
        self.assertEqual("exact", result["status"])
        self.assertEqual(SdcppIdeogram46DevNative.profile, result["profile"])
        self.assertIs(SdcppIdeogram46DevNative, backend_for_profile(result["profile"]))
        (folder / SdcppIdeogram46DevNative.PACKAGE_FILES[2]).unlink()
        incomplete = match_native_layout(_file_set(folder))
        self.assertEqual("incomplete", incomplete["status"])
        self.assertIn("vae", incomplete["candidates"][SdcppIdeogram46DevNative.profile])

    def test_frame_bounds_include_the_exact_aspect_boundary(self):
        for width, height in ((256, 256), (512, 448), (1536, 256), (256, 1536)):
            with self.subTest(valid=(width, height)):
                SdcppIdeogram46DevNative.validate_frame(width, height)
        for width, height in ((128, 256), (256, 128), (1536, 128), (1920, 256),
                              (1536, 1536), (384, 322)):
            with self.subTest(invalid=(width, height)):
                with self.assertRaises(EngineError) as thrown:
                    SdcppIdeogram46DevNative.validate_frame(width, height)
                self.assertEqual("unsupportedFrame", thrown.exception.code)

    def test_check_reports_the_protocol_frame_contract(self):
        result = SdcppIdeogram46DevNative(runner=self.root / "missing").check(None)
        self.assertEqual(256, result["minimumEdge"])
        self.assertEqual(1536, result["maximumEdge"])
        self.assertEqual(65536, result["minimumPixels"])
        self.assertEqual(1572864, result["maximumPixels"])
        self.assertEqual(64, result["frameGrid"])
        self.assertEqual(6.0, result["maximumAspectRatio"])

    def test_recipe_rejects_out_of_bounds_steps_and_scheduler_changes(self):
        frozen = dict(SdcppIdeogram46DevNative.parameters)
        self.assertEqual(frozen, recipe_for_request(SdcppIdeogram46DevNative, frozen))
        for steps in (0, 61):
            with self.subTest(steps=steps), self.assertRaisesRegex(ValueError, "stepsOutsideRecipe"):
                recipe_for_request(SdcppIdeogram46DevNative, dict(frozen, steps=steps))
        with self.assertRaisesRegex(ValueError, "unsupportedRuntime"):
            recipe_for_request(SdcppIdeogram46DevNative, dict(frozen, scheduler="discrete"))


class LibraryMatcherIntegrationTests(unittest.TestCase):
    """The library inspection, plan and routing all use the same matcher."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()
        self.library = model_library.Library(self.root / "private/models.json")

    def tearDown(self):
        self.temporary.cleanup()

    def test_inspection_reports_stable_profile_id(self):
        folder = _write_package(self.root, SdcppFlux2Backend)
        report = model_library.inspect(folder)
        self.assertTrue(report["candidate"])
        self.assertEqual(SdcppFlux2Backend.profile, report.get("profileId"))

    def test_backend_for_uses_profile_id_not_display_text(self):
        folder = _write_package(self.root, SdcppQwenEditNative)
        report = model_library.inspect(folder)
        backend = model_library.backend_for(report)
        self.assertIs(backend, SdcppQwenEditNative)

    def test_ambiguous_folder_is_rejected_by_inspection(self):
        folder = self.root / "mixed"
        folder.mkdir()
        for backend in (SdcppFlux2Backend, SdcppQwenEditNative):
            for name in backend.PACKAGE_FILES:
                (folder / name).write_bytes(b"fixture")
        report = model_library.inspect(folder)
        self.assertEqual("ambiguous", report["status"])
        self.assertFalse(report["candidate"])
        with self.assertRaises(EngineError):
            self.library.add(folder)

    def test_incomplete_folder_shows_missing_roles(self):
        folder = _write_package(self.root, SdcppQwenEditNative)
        projector = SdcppQwenEditNative.PACKAGE_FILES[SdcppQwenEditNative.ROLES["llm_vision"]]
        (folder / projector).unlink()
        report = model_library.inspect(folder)
        self.assertFalse(report["candidate"])
        self.assertIn("llm_vision", report["message"])

    def test_every_package_adds_and_lists_with_profile_id(self):
        for backend in (SdcppBackend, *PACKAGE_BACKENDS):
            with self.subTest(profile=backend.profile):
                folder = _write_package(self.root, backend)
                report = model_library.inspect(folder)
                self.assertTrue(report["candidate"], backend.profile)
                self.assertEqual(backend.profile, report.get("profileId"))
                entry = self.library.add(folder)
                self.assertTrue(entry["candidate"])
                # Cleanup for next iteration
                self.library.remove(entry["id"])

    def test_failed_addition_leaves_existing_entries_usable(self):
        good = _write_package(self.root, SdcppFlux2Backend)
        entry = self.library.add(good)
        # Try to add an ambiguous folder
        mixed = self.root / "mixed"
        mixed.mkdir()
        for backend in (SdcppFlux2Backend, SdcppQwenEditNative):
            for name in backend.PACKAGE_FILES:
                (mixed / name).write_bytes(b"fixture")
        with self.assertRaises(EngineError):
            self.library.add(mixed)
        # The original entry is still there and usable
        reports = self.library.list()["models"]
        self.assertEqual(1, len(reports))
        self.assertEqual(entry["id"], reports[0]["id"])


class EngineMatcherIntegrationTests(unittest.TestCase):
    """engine.backend_for_directory uses the same matcher as inspection."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def test_backend_for_directory_resolves_each_package(self):
        from engine import backend_for_directory
        for backend in (SdcppBackend, *PACKAGE_BACKENDS):
            with self.subTest(profile=backend.profile):
                folder = _write_package(self.root, backend)
                selected = backend_for_directory(folder)
                self.assertIsInstance(selected, backend)

    def test_backend_for_directory_rejects_ambiguous(self):
        from engine import backend_for_directory
        folder = self.root / "mixed"
        folder.mkdir()
        for backend in (SdcppFlux2Backend, SdcppQwenEditNative):
            for name in backend.PACKAGE_FILES:
                (folder / name).write_bytes(b"fixture")
        with self.assertRaises(EngineError) as thrown:
            backend_for_directory(folder)
        self.assertEqual("ambiguousModel", thrown.exception.code)

    def test_backend_for_directory_rejects_unknown(self):
        from engine import backend_for_directory
        folder = self.root / "unknown"
        folder.mkdir()
        (folder / "random.gguf").write_bytes(b"fixture")
        with self.assertRaises(EngineError) as thrown:
            backend_for_directory(folder)
        self.assertEqual("unknownModel", thrown.exception.code)


class QwenImage21Tests(unittest.TestCase):
    """B1/B3: the Qwen-Image-2.1 identity is consistent across package,
    backend, matcher, download eligibility and recipe."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def test_package_definition_matches_plan(self):
        record = model_install.PACKAGES["qwen-image-2-1-gguf"]
        self.assertFalse(record.get("localOnly"))
        self.assertIn("qwen-image-2-1-gguf", {row["id"] for row in model_install.packages()})
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1", record["profile"])
        self.assertEqual(4, len(record["files"]))
        self.assertEqual(11059819128, sum(f["bytes"] for f in record["files"]))
        names = [f["name"] for f in record["files"]]
        self.assertEqual("qwen_image_2.1-Q4_K.gguf", names[0])
        self.assertEqual("Qwen3VL-8B-Instruct-Q4_K_M.gguf", names[1])
        self.assertEqual("mmproj-Qwen3VL-8B-Instruct-F16.gguf", names[2])
        self.assertEqual("qwen_image_2.1_vae_bf16.safetensors", names[3])

    def test_backend_identity_matches_plan(self):
        self.assertEqual("qwen-image-2-1-gguf", SdcppQwenImage21Native.PACKAGE_ID)
        self.assertEqual("qwen-image-2-1-native", SdcppQwenImage21Native.model_id)
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1", SdcppQwenImage21Native.profile)
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1-native-1", SdcppQwenImage21Native.identifier)
        self.assertEqual({"llm": 1, "llm_vision": 2, "vae": 3}, SdcppQwenImage21Native.ROLES)

    def test_recipe_is_the_pinned_runner_guide(self):
        p = SdcppQwenImage21Native.parameters
        self.assertEqual(20, p["steps"])
        self.assertEqual(6.0, p["cfgScale"])
        self.assertEqual("euler", p["samplingMethod"])
        self.assertEqual(1, p["seed"])
        self.assertEqual("qwen_image_2_1", p["referencePreset"])
        self.assertEqual((4, 60), SdcppQwenImage21Native.STEP_BOUNDS)
        # Unlike 2511: no zero-cond-t or flow-shift flags.
        self.assertEqual((), SdcppQwenImage21Native.EXTRA_RUNNER_FLAGS)

    def test_command_uses_underscore_vision_flag(self):
        runner = self.root / "sd-cli"
        runner.write_text("#!/bin/sh\nexit 0\n")
        runner.chmod(0o700)
        package = self.root / "pkg"
        package.mkdir()
        for name in SdcppQwenImage21Native.PACKAGE_FILES:
            (package / name).write_bytes(b"fixture")
        flags = [str(item) for item in SdcppQwenImage21Native.runner_command(
            runner, package, Path("/job"), 512, 448, dict(SdcppQwenImage21Native.parameters))]
        self.assertIn("--llm_vision", flags)
        self.assertNotIn("--llm-vision", flags)
        self.assertEqual(str(package / SdcppQwenImage21Native.PACKAGE_FILES[2]),
                         flags[flags.index("--llm_vision") + 1])
        self.assertEqual("6.0", flags[flags.index("--cfg-scale") + 1])
        self.assertEqual("20", flags[flags.index("--steps") + 1])
        self.assertNotIn("--flow-shift", flags)
        self.assertNotIn("--model-args", flags)

    def test_matcher_resolves_qwen21_layout(self):
        folder = _write_package(self.root, SdcppQwenImage21Native)
        result = match_native_layout(_file_set(folder))
        self.assertEqual("exact", result["status"])
        self.assertEqual(SdcppQwenImage21Native.profile, result["profile"])
        self.assertIs(SdcppQwenImage21Native, result["backend"])

    def test_missing_projector_reports_llm_vision_role(self):
        folder = _write_package(self.root, SdcppQwenImage21Native)
        projector = SdcppQwenImage21Native.PACKAGE_FILES[2]
        (folder / projector).unlink()
        result = match_native_layout(_file_set(folder))
        self.assertEqual("incomplete", result["status"])
        self.assertIn("llm_vision", result["candidates"][SdcppQwenImage21Native.profile])

    def test_vae_is_distinct_from_2511_vae(self):
        # The 2.1 VAE is not interchangeable with the 2511 VAE.
        vae_21 = SdcppQwenImage21Native.PACKAGE_FILES[3]
        vae_2511 = SdcppQwenEditNative.PACKAGE_FILES[3]
        self.assertNotEqual(vae_21, vae_2511)
        self.assertEqual("qwen_image_2.1_vae_bf16.safetensors", vae_21)

    def test_backend_for_profile_resolves(self):
        self.assertIs(SdcppQwenImage21Native,
                      backend_for_profile("sdcpp-80c4707-qwen-image-2-1"))

    def test_2511_and_21_coexist_as_distinct_profiles(self):
        self.assertNotEqual(SdcppQwenEditNative.profile, SdcppQwenImage21Native.profile)
        self.assertNotEqual(SdcppQwenEditNative.model_id, SdcppQwenImage21Native.model_id)
        self.assertNotEqual(SdcppQwenEditNative.identifier, SdcppQwenImage21Native.identifier)
        self.assertNotEqual(SdcppQwenEditNative.PACKAGE_FILES[0],
                            SdcppQwenImage21Native.PACKAGE_FILES[0])


class QwenImage21TurboTests(unittest.TestCase):
    """B4: the Qwen-Image-2.1-Turbo identity. Fixed 8-step sigma schedule,
    CFG 1.0, no step override. Shares encoder/projector/VAE pins with 2.1."""

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.root = Path(self.temporary.name).resolve()

    def tearDown(self):
        self.temporary.cleanup()

    def test_package_definition(self):
        record = model_install.PACKAGES["qwen-image-2-1-turbo-gguf"]
        self.assertTrue(record.get("localOnly"))
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1-turbo", record["profile"])
        self.assertEqual(4, len(record["files"]))
        names = [f["name"] for f in record["files"]]
        self.assertEqual("qwen-image-2.1-turbo-Q4_K_M.gguf", names[0])
        # Encoder, projector and VAE are the same pins as ordinary 2.1.
        regular = model_install.PACKAGES["qwen-image-2-1-gguf"]
        for i in (1, 2, 3):
            self.assertEqual(regular["files"][i]["name"], record["files"][i]["name"])
            self.assertEqual(regular["files"][i]["sha256"], record["files"][i]["sha256"])
            self.assertEqual(regular["files"][i]["bytes"], record["files"][i]["bytes"])
        # The transformer is a different checkpoint.
        self.assertNotEqual(regular["files"][0]["sha256"], record["files"][0]["sha256"])

    def test_backend_identity(self):
        self.assertEqual("qwen-image-2-1-turbo-gguf", SdcppQwenImage21TurboNative.PACKAGE_ID)
        self.assertEqual("qwen-image-2-1-turbo-native", SdcppQwenImage21TurboNative.model_id)
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1-turbo", SdcppQwenImage21TurboNative.profile)
        self.assertEqual("sdcpp-80c4707-qwen-image-2-1-turbo-native-1", SdcppQwenImage21TurboNative.identifier)

    def test_recipe_is_fixed_eight_step_schedule(self):
        p = SdcppQwenImage21TurboNative.parameters
        self.assertEqual(8, p["steps"])
        self.assertEqual(1.0, p["cfgScale"])
        self.assertEqual("euler", p["samplingMethod"])
        self.assertEqual(1, p["seed"])
        # Step bounds pinned to exactly 8: no override is meaningful.
        self.assertEqual((8, 8), SdcppQwenImage21TurboNative.STEP_BOUNDS)
        self.assertEqual(("--sigmas", "qwen-image-2.1-turbo"),
                         SdcppQwenImage21TurboNative.EXTRA_RUNNER_FLAGS)

    def test_command_includes_sigmas_preset(self):
        runner = self.root / "sd-cli"
        runner.write_text("#!/bin/sh\nexit 0\n")
        runner.chmod(0o700)
        package = self.root / "pkg"
        package.mkdir()
        for name in SdcppQwenImage21TurboNative.PACKAGE_FILES:
            (package / name).write_bytes(b"fixture")
        flags = [str(item) for item in SdcppQwenImage21TurboNative.runner_command(
            runner, package, Path("/job"), 512, 448, dict(SdcppQwenImage21TurboNative.parameters))]
        self.assertIn("--sigmas", flags)
        self.assertEqual("qwen-image-2.1-turbo", flags[flags.index("--sigmas") + 1])
        self.assertEqual("1.0", flags[flags.index("--cfg-scale") + 1])
        self.assertEqual("8", flags[flags.index("--steps") + 1])
        self.assertIn("--llm_vision", flags)

    def test_step_override_rejected_outside_eight(self):
        from sdcpp_backend import recipe_for_request
        frozen = dict(SdcppQwenImage21TurboNative.parameters)
        # Exactly 8 is accepted.
        self.assertEqual(frozen, recipe_for_request(SdcppQwenImage21TurboNative, dict(frozen)))
        # Anything else is refused.
        for steps in (4, 7, 9, 20):
            with self.assertRaises(ValueError) as thrown:
                recipe_for_request(SdcppQwenImage21TurboNative, dict(frozen, steps=steps))
            self.assertEqual("stepsOutsideRecipe", str(thrown.exception))

    def test_matcher_resolves_turbo_layout(self):
        folder = _write_package(self.root, SdcppQwenImage21TurboNative)
        result = match_native_layout(_file_set(folder))
        self.assertEqual("exact", result["status"])
        self.assertEqual(SdcppQwenImage21TurboNative.profile, result["profile"])

    def test_turbo_and_regular_2_1_are_distinct(self):
        self.assertNotEqual(SdcppQwenImage21Native.profile, SdcppQwenImage21TurboNative.profile)
        self.assertNotEqual(SdcppQwenImage21Native.model_id, SdcppQwenImage21TurboNative.model_id)
        self.assertNotEqual(SdcppQwenImage21Native.PACKAGE_FILES[0],
                            SdcppQwenImage21TurboNative.PACKAGE_FILES[0])
        # But they share the encoder, projector and VAE file names.
        for i in (1, 2, 3):
            self.assertEqual(SdcppQwenImage21Native.PACKAGE_FILES[i],
                             SdcppQwenImage21TurboNative.PACKAGE_FILES[i])

    def test_backend_for_profile_resolves(self):
        self.assertIs(SdcppQwenImage21TurboNative,
                      backend_for_profile("sdcpp-80c4707-qwen-image-2-1-turbo"))


if __name__ == "__main__":
    unittest.main()

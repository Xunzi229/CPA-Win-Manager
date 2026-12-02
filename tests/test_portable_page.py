from pathlib import Path
import gc
import json
from types import SimpleNamespace
import time
import tempfile
import tkinter as tk
from tkinter import ttk
import unittest
from unittest.mock import Mock, patch

from cpa_manager.ui.pages.portable import PortablePage
from cpa_manager.app import App
from cpa_manager.core.runtime import default_download_directory
from cpa_manager.core.backups import BackupCleanupError, portable_backup_prefix
from cpa_manager.core.download import DownloadControl
from cpa_manager.core.locking import update_lock


class SoftwareSwitchTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name).resolve()
        self.window = tk.Tk()
        self.window.withdraw()
        self.profiles = [{"name": name, "repository": repo, "mode": "便携安装"}
                         for name, repo in (("A", "https://github.com/owner/a"),
                                           ("B", "https://github.com/owner/b"), ("Empty", ""))]
        for i, profile in enumerate(self.profiles):
            profile["id"] = str(i)
        app = SimpleNamespace(window=self.window, custom_profiles=self.profiles,
                              manager_busy=False, save=Mock())
        self.page = PortablePage(app, ttk.Notebook(self.window), self.root)
        self.page.check = Mock()
        self.page.cancel_event.clear()

    def tearDown(self):
        for child in list(self.window.children.values()):
            if isinstance(child, tk.Toplevel):
                child.destroy()
        for timer in self.window.tk.call("after", "info"):
            self.window.after_cancel(timer)
        self.window.destroy()
        del self.page, self.window
        gc.collect()

    def flush_timer(self):
        time.sleep(0.3)
        self.window.update()

    def test_permission_error_shows_admin_restart_button(self):
        self.assertFalse(self.page.restart_admin_button.winfo_manager())
        self.page.status.set("D:\\ssr\\FlClash：无法结束占用安装目录的进程 PID 4184，请以相同权限运行管理器。")
        self.assertEqual(self.page.restart_admin_button.winfo_manager(), "pack")
        self.page.status.set("无法停止占用安装目录的服务 FlClashHelperService，请以管理员身份运行管理器。")
        self.assertEqual(self.page.restart_admin_button.winfo_manager(), "pack")
        self.page.status.set("安装完成。")
        self.assertFalse(self.page.restart_admin_button.winfo_manager())

    def test_admin_restart_launches_then_closes_current_manager(self):
        self.page.app.close = Mock()
        with patch("cpa_manager.ui.pages.portable.launch_elevated_manager") as launch:
            self.page.restart_as_admin()
        launch.assert_called_once_with()
        self.page.app.close.assert_called_once_with()

    def test_cancelled_admin_restart_keeps_current_manager_open(self):
        self.page.app.close = Mock()
        self.page.status.set("无法结束占用安装目录的进程 PID 4184，请以相同权限运行管理器。")
        with patch("cpa_manager.ui.pages.portable.launch_elevated_manager", side_effect=OSError("已取消")), \
             patch("cpa_manager.ui.pages.portable.messagebox.showerror"):
            self.page.restart_as_admin()
        self.page.app.close.assert_not_called()
        self.assertEqual(self.page.restart_admin_button.winfo_manager(), "pack")

    def test_switch_does_not_fetch_selected_software(self):
        self.page.names.set("B")
        self.page.select()
        self.flush_timer()
        self.page.check.assert_not_called()
        self.assertEqual(self.page.variables["repository"].get(), "https://github.com/owner/b")

    def test_text_edits_are_debounced_and_saved_without_button(self):
        self.page.variables["preserve"].set("config")
        self.page.variables["preserve"].set("config.yaml;data")
        self.page.app.save.assert_not_called()
        time.sleep(0.65)
        self.window.update()
        self.page.app.save.assert_called_once()
        self.assertEqual(self.profiles[0]["preserve"], "config.yaml;data")
        self.assertEqual(self.page.save_status.get(), "配置已自动保存")
        self.assertNotIn("保存配置", [w.cget("text") for w, _ in self.page.widgets if isinstance(w, ttk.Button)])

    def test_repository_requires_double_click_and_relocks_after_commit_or_switch(self):
        entry = self.page.repository_entry
        self.assertEqual(str(entry.cget("state")), "readonly")
        self.page.edit_repository()
        self.assertEqual(str(entry.cget("state")), "normal")
        self.page.variables["repository"].set("https://github.com/owner/new")
        self.page.finish_repository_edit()
        self.assertEqual(self.profiles[0]["repository"], "https://github.com/owner/new")
        self.assertEqual(str(entry.cget("state")), "readonly")
        self.page.edit_repository()
        self.page.select(index=1)
        self.assertEqual(str(entry.cget("state")), "readonly")
        self.page.busy = True
        self.page.edit_repository()
        self.assertEqual(str(entry.cget("state")), "readonly")

    def test_invalid_repository_remains_editable_after_attempted_commit(self):
        self.page.edit_repository()
        self.page.variables["repository"].set("invalid")
        self.page.finish_repository_edit()
        self.assertEqual(str(self.page.repository_entry.cget("state")), "normal")
        self.assertEqual(self.profiles[0]["repository"], "https://github.com/owner/a")

    def test_repository_auto_save_rejects_incomplete_and_duplicate_addresses(self):
        for address in ("https://github.com/owner/", "https://github.com/owner/b"):
            self.page.variables["repository"].set(address)
            self.page.auto_save()
            self.assertEqual(self.profiles[0]["repository"], "https://github.com/owner/a")
            self.assertIn("未保存", self.page.save_status.get())
        self.page.app.save.assert_not_called()
        self.page.variables["repository"].set("https://github.com/owner/new")
        self.page.auto_save()
        self.assertEqual(self.profiles[0]["repository"], "https://github.com/owner/new")
        self.page.app.save.assert_called_once()
        self.page.check.assert_not_called()

    def test_row_switch_flushes_pending_edit_without_saving_it_to_next_row(self):
        self.page.variables["preserve"].set("data")
        self.page.select(index=1)
        self.assertEqual(self.profiles[0]["preserve"], "data")
        self.assertEqual(self.profiles[1]["preserve"], "")
        self.assertIsNone(self.page.save_timer)
        self.page.app.save.reset_mock()
        time.sleep(0.65)
        self.window.update()
        self.page.app.save.assert_not_called()

    def test_auto_save_failure_is_visible_without_modal_and_can_retry(self):
        self.page.variables["preserve"].set("data")
        self.page.app.save.side_effect = OSError("locked")
        with patch("cpa_manager.ui.pages.portable.messagebox.showerror") as dialog:
            self.page.auto_save()
        dialog.assert_not_called()
        self.assertIn("自动保存失败", self.page.save_status.get())
        self.page.app.save.side_effect = None
        self.page.variables["preserve"].set("data;config.yaml")
        self.page.auto_save()
        self.assertEqual(self.page.save_status.get(), "配置已自动保存")

    def test_rapid_switch_does_not_query_releases(self):
        self.page.names.set("B")
        self.page.select()
        self.page.names.set("A")
        self.page.select()
        self.flush_timer()
        self.page.check.assert_not_called()
        self.assertEqual(self.page.profile["name"], "A")

    def test_empty_repository_cancels_pending_query(self):
        self.page.names.set("B")
        self.page.select()
        self.page.names.set("Empty")
        self.page.select()
        self.flush_timer()
        self.page.check.assert_not_called()

    def test_switch_reuses_local_versions_without_saving_settings(self):
        for profile in self.profiles:
            profile["directory"] = str(self.root)
        self.page.variables["directory"].set(str(self.root))
        self.page.select(index=0)
        self.page.persist()
        with patch("cpa_manager.ui.pages.portable.backend.local_version", return_value="v1") as local:
            self.page.local_versions.clear()
            self.page.update_labels()
            self.assertEqual(local.call_count, 2)
            local.reset_mock()
            self.page.app.save.reset_mock()
            for index in (1, 0, 1, 0):
                self.page.select(index=index)
            local.assert_not_called()
            self.page.app.save.assert_not_called()

    def test_portable_directory_can_be_added_again_as_an_independent_row(self):
        first = str(self.root / "apps-one" / "same-name")
        second = str(self.root / "apps-two" / "same-name")
        self.profiles[0]["directory"] = first
        self.profiles[1]["directory"] = second
        self.page.profile = None
        self.page.refresh_names()
        self.assertEqual(self.page.selector["values"][:2], (first, second))
        self.page.choose_portable(second)
        self.assertIs(self.page.profile, self.profiles[3])
        self.assertEqual(self.page.target(), Path(second).resolve())
        self.assertEqual(self.page.variables["repository"].get(), "")
        self.assertEqual(self.profiles[1]["repository"], "https://github.com/owner/b")
        self.assertEqual(len(self.profiles), 4)

    def test_repository_uniqueness_ignores_case_and_release_url_variants(self):
        self.page.selector.current(2)
        self.page.select()
        for address in ("https://github.com/OWNER/A/releases/latest", "https://github.com/owner/a.git"):
            self.page.variables["repository"].set(address)
            self.assertFalse(self.page.persist())
            self.assertEqual(self.profiles[2]["repository"], "")
        self.page.variables["repository"].set("https://github.com/owner/unique")
        self.assertTrue(self.page.persist())
        self.assertEqual(self.profiles[2]["repository"], "https://github.com/owner/unique")

    def test_inline_address_edit_rejects_duplicate_then_saves_new_repository(self):
        self.assertEqual(self.page.address_value("1", "repository"), self.profiles[1]["repository"])
        self.assertFalse(self.page.address_commit("1", "repository", "https://github.com/OWNER/A/releases/latest"))
        self.assertEqual(self.profiles[1]["repository"], "https://github.com/owner/b")
        self.assertTrue(self.page.address_commit("1", "repository", "https://github.com/owner/new"))
        self.assertEqual(self.page.table.set("1", "repository"), "https://github.com/owner/new")
        self.page.check.assert_not_called()

    def test_directory_edit_preserves_identity_and_catalog_and_reads_new_local_version(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            old, new = root / "old", root / "new"
            old.mkdir()
            new.mkdir()
            original = old / "keep.txt"
            original.write_text("keep", encoding="utf-8")
            self.page.variables["directory"].set(str(old))
            self.page.persist()
            profile = self.page.profile
            profile.update(selected_version="v2", selected_asset="tool.zip")
            catalog = [{"tag": "v2", "assets": [{"name": "tool.zip", "size": 2}]}]
            self.page.row_catalogs[profile["id"]] = catalog
            (new / ".github-install.json").write_text(json.dumps({"repository": profile["repository"], "version": "v1"}), encoding="utf-8")
            self.assertEqual(self.page.address_value(profile["id"], "directory"), str(old))
            self.assertTrue(self.page.address_commit(profile["id"], "directory", str(new)))
            self.assertIs(self.page.profile, profile)
            self.assertEqual(self.page.table.set(profile["id"], "directory"), str(new.resolve()))
            self.assertEqual(self.page.table.set(profile["id"], "local"), "v1")
            self.assertEqual(profile["selected_version"], "v2")
            self.assertEqual(profile["selected_asset"], "tool.zip")
            self.assertIs(self.page.row_catalogs[profile["id"]], catalog)
            self.assertEqual(original.read_text(encoding="utf-8"), "keep")
            self.page.check.assert_not_called()

    def test_portable_rows_sort_by_installation_within_pin_groups(self):
        first, installed, last = self.profiles
        first["pinned"] = installed["pinned"] = True
        installed["directory"] = str(self.root)
        metadata = self.root / ".github-install.json"
        metadata.write_text(json.dumps({"repository": installed["repository"], "version": "v1"}), encoding="utf-8")

        self.page.update_labels()
        self.assertEqual(self.page.table.get_children(), (installed["id"], first["id"], last["id"]))
        self.page.table_order.sort("repository")
        self.assertEqual(self.page.table.get_children(), (installed["id"], first["id"], last["id"]))

        metadata.unlink()
        self.page.update_labels()
        self.assertEqual(self.page.table.get_children(), (first["id"], installed["id"], last["id"]))

    def test_invalid_directory_and_failed_save_keep_previous_directory(self):
        with tempfile.TemporaryDirectory() as directory:
            self.page.variables["directory"].set(directory)
            self.page.persist()
            occupied = Path(directory) / "file.txt"
            occupied.touch()
            for value in ("", str(occupied)):
                self.assertFalse(self.page.change_directory(value))
                self.assertEqual(self.page.profile["directory"], directory)
            self.page.app.save.side_effect = OSError("locked")
            with patch("cpa_manager.ui.pages.portable.messagebox.showerror"):
                self.assertFalse(self.page.change_directory(str(Path(directory) / "next")))
            self.assertEqual(self.page.profile["directory"], directory)
            self.assertEqual(self.page.variables["directory"].get(), directory)

    def test_choose_directory_targets_selected_row_and_cancel_keeps_it(self):
        self.page.table.selection_set("1")
        self.page.table_selected()
        with tempfile.TemporaryDirectory() as directory:
            with patch("cpa_manager.ui.pages.portable.filedialog.askdirectory", return_value=directory):
                self.page.choose_directory()
            self.assertEqual(self.profiles[1]["directory"], str(Path(directory).resolve()))
            self.assertEqual(self.profiles[0]["directory"], "")
            with patch("cpa_manager.ui.pages.portable.filedialog.askdirectory", return_value=""):
                self.page.choose_directory()
            self.assertEqual(self.profiles[1]["directory"], str(Path(directory).resolve()))

    def test_backup_cleanup_uses_selected_directory_and_requires_confirmation(self):
        self.page.start = Mock()
        self.page.table.selection_set("1")
        self.page.table_selected()
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            self.page.variables["directory"].set(str(root))
            self.page.persist()
            backup = root / (portable_backup_prefix(self.profiles[1]["repository"]) + "a" * 32)
            backup.mkdir()
            self.assertEqual(self.page.action_label("1", "clear", "清空安装备份"), "清空安装备份 (1)")
            with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=False):
                self.page.clear_backups()
            self.page.start.assert_not_called()
            with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True):
                self.page.clear_backups()
            task = self.page.start.call_args.args[0]
            from cpa_manager.core.download import DownloadControl
            task(Mock(), DownloadControl())
            self.assertFalse(backup.exists())
            self.assertEqual(self.page.action_label("1", "clear", "清空安装备份"), "清空安装备份")
            self.assertIs(self.page.profile, self.profiles[1])
            self.page.check.assert_not_called()

    def test_clear_all_backups_confirms_each_directory_once_and_keeps_new_backups(self):
        button = self.page.clear_all_button
        self.assertTrue(button.instate(["disabled"]))
        with patch("cpa_manager.ui.pages.portable.messagebox.askyesno") as confirm:
            button.invoke()
        confirm.assert_not_called()
        shared, other, unlisted = (self.root / name for name in ("shared", "other", "unlisted"))
        for profile, directory in zip(self.profiles, (shared, shared, other)):
            profile["directory"] = str(directory)
        backups = [shared / (portable_backup_prefix(profile["repository"]) + "a" * 32)
                   for profile in self.profiles[:2]]
        backups.append(other / (".install-backup-" + "b" * 32))
        unlisted_backup = unlisted / (".install-backup-" + "c" * 32)
        for backup in (*backups, unlisted_backup):
            backup.mkdir(parents=True)
        installed = shared / "tool.exe"
        installed.write_bytes(b"live")
        self.page.update_labels()
        self.assertTrue(button.instate(["!disabled"]))
        self.page.start = Mock()
        with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=False):
            button.invoke()
        self.page.start.assert_not_called()
        self.assertTrue(all(backup.exists() for backup in backups))

        with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True) as confirm:
            button.invoke()
        self.assertIn("2 个安装目录中的 3 个备份", confirm.call_args.args[1])
        new_backup = shared / (".install-backup-" + "d" * 32)
        new_backup.mkdir()
        emit = Mock()
        self.page.start.call_args.args[0](emit, DownloadControl())
        self.assertTrue(all(not backup.exists() for backup in backups))
        self.assertEqual(installed.read_bytes(), b"live")
        self.assertTrue(unlisted_backup.exists())
        self.assertTrue(new_backup.exists())
        emit.assert_called_with("progress", (100, "已清理 3 个安装备份。"))
        new_backup.rmdir()
        self.page.events.put(("done", None, self.page.generation))
        self.page.poll()
        self.assertTrue(button.instate(["disabled"]))

    def test_clear_all_backups_continues_after_locked_directory(self):
        locked, available = (self.root / name for name in ("locked", "available"))
        for profile, directory in zip(self.profiles, (locked, available)):
            profile["directory"] = str(directory)
            (directory / (".install-backup-" + "a" * 32)).mkdir(parents=True)
        self.page.start = Mock()
        with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True):
            self.page.clear_all_backups()
        with update_lock(locked), self.assertRaisesRegex(BackupCleanupError, "已清理 1 个备份"):
            self.page.start.call_args.args[0](Mock(), DownloadControl())
        self.assertEqual(len(list(locked.glob(".install-backup-*"))), 1)
        self.assertEqual(list(available.glob(".install-backup-*")), [])

    def test_shared_directory_cleanup_preserves_other_rows_and_refreshes_labels(self):
        from cpa_manager.core.download import DownloadControl
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            for profile in self.profiles[:2]:
                profile["directory"] = str(root)
                (root / (portable_backup_prefix(profile["repository"]) + "a" * 32)).mkdir()
            legacy = root / (".install-backup-" + "b" * 32)
            legacy.mkdir()
            self.page.variables["directory"].set(str(root))
            self.page.persist()
            self.page.start = Mock()
            with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True) as confirm:
                self.page.clear_backups()
            self.assertIn("仅清理软件", confirm.call_args.args[1])
            self.page.start.call_args.args[0](Mock(), DownloadControl())
            self.assertEqual(self.page.action_label("0", "clear", ""), "清理旧版共用备份 (1)")
            self.assertEqual(self.page.action_label("1", "clear", ""), "清空安装备份 (1)")
            self.assertTrue(legacy.exists())
            with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True) as confirm:
                self.page.clear_backups()
            self.assertEqual(confirm.call_args.args[0], "清理旧版共用备份")
            self.assertIn("所有旧版共用备份", confirm.call_args.args[1])
            self.page.start.call_args.args[0](Mock(), DownloadControl())
            self.assertFalse(legacy.exists())
            self.assertEqual(self.page.action_label("0", "clear", ""), "清空安装备份")
            self.assertEqual(self.page.action_label("1", "clear", ""), "清空安装备份 (1)")
            self.page.row_actions.schedule_render = Mock()
            self.page.update_labels = Mock()
            self.page.events.put(("done", None, self.page.generation))
            self.page.poll()
            self.page.update_labels.assert_called_once_with()

    def test_shared_directory_import_chooses_unregistered_record_without_stale_version(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            one = self.profiles[0]["repository"]
            other = "https://github.com/owner/unregistered"
            data = {"repository": one, "version": "v1", "asset": "one.zip", "software": {
                one: {"version": "v1", "asset": "one.zip"},
                other: {"version": "v2", "asset": "other.zip"}}}
            (root / ".github-install.json").write_text(json.dumps(data), encoding="utf-8")
            self.page.choose_portable(directory)
            self.assertEqual(self.page.profile["repository"], other)
            self.assertEqual(self.page.profile["local_version"], "v2")
            self.assertEqual(self.page.profile["selected_asset"], "other.zip")
            self.page.choose_portable(directory)
            self.assertEqual(self.page.profile["repository"], "")
            self.assertNotIn("local_version", self.page.profile)
            self.assertNotIn("selected_asset", self.page.profile)

    def test_fixed_actions_use_clicked_portable_row_and_do_not_run_while_busy(self):
        self.page.install = Mock()
        self.page.open_folder = Mock()
        self.page.clear_backups = Mock()
        for action, command in (("install", self.page.install), ("open", self.page.open_folder), ("clear", self.page.clear_backups)):
            self.page.row_actions.activate("1", action)
            command.assert_called_once()
            self.assertIs(self.page.profile, self.profiles[1])
        self.page.busy = True
        self.page.row_actions.activate("0", "open")
        self.page.open_folder.assert_called_once()
        self.assertIs(self.page.profile, self.profiles[1])
        self.page.check.assert_not_called()

    def test_install_action_is_gray_but_clickable_without_a_newer_selected_version(self):
        self.profiles[0]["directory"] = str(self.root)
        self.page.install = Mock()
        with patch("cpa_manager.ui.pages.portable.backend.local_version", return_value="v3.3.16"):
            for selected, enabled in (("3.3.16", False), ("v3.3.15", False), ("v3.3.17", True)):
                with self.subTest(selected=selected):
                    self.profiles[0]["selected_version"] = selected
                    self.page.update_labels()
                    self.assertEqual(self.page.row_actions.muted("0", "install"), not enabled)
                    self.assertTrue(self.page.row_actions.enabled("0", "install"))
                    self.assertTrue(self.page.row_actions.enabled("0", "check"))
                    self.assertTrue(self.page.row_actions.enabled("0", "open"))
                    if not enabled:
                        self.page.row_actions.activate("0", "install")
                        self.page.install.assert_called_once()
                        self.page.install.reset_mock()

        with patch("cpa_manager.ui.pages.portable.backend.local_version", return_value=None):
            self.page.local_versions.clear()
            self.page.update_labels()
        self.assertTrue(self.page.row_actions.enabled("0", "install"))
        self.assertFalse(self.page.row_actions.muted("0", "install"))

    def test_fixed_action_does_not_run_on_previous_row_when_selection_save_fails(self):
        self.page.open_folder = Mock()
        self.page.variables["repository"].set("invalid")
        self.page.row_actions.activate("1", "open")
        self.page.open_folder.assert_not_called()
        self.assertIs(self.page.profile, self.profiles[0])

    def test_duplicate_empty_directory_records_select_and_remove_by_row(self):
        directory = str(self.root / "shared-root")
        self.page.choose_portable(directory)
        first = self.page.profile
        self.page.choose_portable(directory)
        second = self.page.profile
        self.assertIsNot(first, second)
        self.assertNotEqual(first["id"], second["id"])
        self.page.table.selection_set(first["id"])
        self.page.table_selected()
        self.assertIs(self.page.profile, first)
        with patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True):
            self.page.remove()
        self.assertFalse(any(p is first for p in self.profiles))
        self.assertTrue(any(p is second for p in self.profiles))

    def test_new_portable_directory_creates_independent_record(self):
        directory = str(self.root / "new-software")
        self.page.choose_portable(directory)
        self.assertEqual(self.page.names.get(), directory)
        self.assertEqual(self.page.profile["directory"], directory)
        self.assertEqual(self.page.variables["repository"].get(), "")
        self.assertEqual(self.profiles[0]["repository"], "https://github.com/owner/a")




    def test_settings_directory_survives_profile_save_and_failed_save_rolls_back(self):
        app = self.page.app
        app.proxy_settings = {"enabled": False, "url": ""}
        app.proxy_status = Mock()
        App.set_settings(app, False, "", "")
        self.assertEqual(Path(app.installer_download_directory), default_download_directory().resolve())
        directory = str(self.root / "downloads-from-settings")
        App.set_settings(app, False, "", directory)
        self.page.persist()
        self.assertEqual(app.installer_download_directory, directory)
        app.save.side_effect = OSError("save failed")
        with self.assertRaises(OSError):
            App.set_settings(app, True, "http://127.0.0.1:7890", str(self.root / "other-downloads"))
        self.assertEqual(app.installer_download_directory, directory)
        self.assertEqual(app.proxy_settings, {"enabled": False, "url": ""})

    def test_pause_resume_and_option_change_reset_state(self):
        self.assertFalse(self.page.pause_button.winfo_manager())
        self.assertEqual(self.page.pause_button.master, self.page.progress.master)
        self.page.cancel_event.clear()
        self.page.downloading = True
        self.page.pause_button.pack(side="left")
        self.page.progress.configure(value=30)
        self.page.write("old download")
        self.page.toggle_pause()
        self.assertTrue(self.page.cancel_event.paused.is_set())
        self.assertEqual(self.page.pause_button["text"], "▶")
        self.page.toggle_pause()
        self.assertFalse(self.page.cancel_event.paused.is_set())
        self.assertEqual(self.page.pause_button["text"], "⏸")
        old_generation = self.page.generation
        self.page.asset_changed()
        self.assertFalse(self.page.pause_button.winfo_manager())
        self.assertEqual(float(self.page.progress["value"]), 0)
        self.assertIn("old download", self.page.log.get("1.0", "end"))
        self.page.clear_log()
        self.assertEqual(self.page.log.get("1.0", "end").strip(), "")
        self.page.events.put(("progress", (60, "stale progress"), old_generation))
        self.page.poll()
        self.assertEqual(float(self.page.progress["value"]), 0)
        self.assertNotEqual(self.page.status.get(), "stale progress")

    def test_release_query_auto_selects_matching_package(self):
        assets = [{"name": name, "size": 1024} for name in
                  ("tool-windows-arm64.zip", "tool-windows-x64.zip", "tool-linux-x64.zip")]
        release = {"repository": "https://github.com/owner/a", "tag": "v1", "notes": "", "assets": assets}
        self.page.events.put(("release", release))
        with patch("cpa_manager.backends.github.windows_architecture", return_value="amd64"):
            self.page.poll()
        self.assertTrue(self.page.asset.get().startswith("tool-windows-x64.zip"))
        self.assertGreaterEqual(self.page.asset_selector.current(), 0)

    def test_inline_version_updates_package_without_changing_latest(self):
        releases = [{"repository": "https://github.com/owner/a", "tag": tag, "notes": "",
                     "assets": [{"name": f"tool-windows-x64-{tag}.zip", "size": 1024}]}
                    for tag in ("v2", "v1")]
        self.page.events.put(("catalog", releases))
        with patch("cpa_manager.backends.github.windows_architecture", return_value="amd64"):
            self.page.poll()
            self.page.inline_commit("0", "version", "v1")
        self.assertEqual(self.page.release["tag"], "v1")
        self.assertEqual(self.page.profile["latest_version"], "v2")
        self.assertEqual(self.page.profile["selected_version"], "v1")
        self.assertIn("v1.zip", self.page.table.set("0", "package"))
        self.assertIn("KB", self.page.table.set("0", "size"))
        self.assertEqual(self.page.table.set("0", "package"), "tool-windows-x64-v1.zip")
        self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == "0")["latest_version"], "v2")

    def test_context_menu_targets_right_clicked_row(self):
        menu = Mock()
        event = SimpleNamespace(x=10, y=10, x_root=20, y_root=20)
        with patch.object(self.page.table, "identify_row", return_value="1"), \
             patch("cpa_manager.ui.pages.portable.tk.Menu", return_value=menu):
            self.page.context_menu(event)
        self.assertIs(self.page.profile, self.profiles[1])
        self.assertEqual(self.page.table.selection(), ("1",))
        commands = {call.kwargs["label"]: call.kwargs["command"] for call in menu.add_command.call_args_list}
        commands["检查更新 / 获取版本"]()
        self.page.check.assert_called_once()

    def test_clicking_uncached_rows_and_cells_does_not_fetch_versions(self):
        for row in ("1", "0", "1"):
            self.page.table.selection_set(row)
            self.page.table_selected()
            for key in ("version", "package"):
                self.page.inline_choices(row, key)
        self.flush_timer()
        self.page.check.assert_not_called()
        self.assertIs(self.page.profile, self.profiles[1])

    def test_inline_package_choice_is_saved_on_its_row(self):
        release = {"repository": "https://github.com/owner/a", "tag": "v1", "notes": "",
                   "assets": [{"name": "tool-x64.zip", "size": 1024}, {"name": "tool-x86.zip", "size": 2048}]}
        self.page.events.put(("catalog", [release]))
        self.page.poll()
        values, _ = self.page.inline_choices("0", "package")
        choice = next(v for v in values if "x86" in v)
        self.page.inline_commit("0", "package", choice)
        self.assertEqual(self.profiles[0]["selected_asset"], "tool-x86.zip")
        self.assertIn("tool-x86.zip", self.page.table.set("0", "package"))
        self.assertEqual(self.page.table.set("0", "size"), "2.00 KB")
        self.assertNotIn("selected_asset", self.profiles[1])
        self.assertEqual(self.page.asset_selector.get(), "tool-x86.zip")

    def test_lower_package_selector_updates_table_and_survives_row_switch(self):
        release = {"repository": self.profiles[0]["repository"], "tag": "v1", "notes": "",
                   "assets": [{"name": "tool-x64.zip", "size": 1024}, {"name": "tool-x86.zip", "size": 2048}]}
        self.page.events.put(("catalog", [release]))
        self.page.poll()
        self.page.asset_selector.set("tool-x86.zip")
        self.page.asset_selector.event_generate("<<ComboboxSelected>>")
        self.assertEqual(self.profiles[0]["selected_asset"], "tool-x86.zip")
        self.assertEqual(self.page.table.set("0", "package"), "tool-x86.zip")
        self.assertEqual(self.page.table.set("0", "size"), "2.00 KB")
        self.page.select(index=1)
        self.assertEqual(self.page.asset_selector.get(), "")
        self.assertEqual(len(self.page.asset_selector["values"]), 0)
        self.page.select(index=0)
        self.assertEqual(self.page.asset_selector.get(), "tool-x86.zip")
        self.page.check.assert_not_called()

    def test_catalog_keeps_latest_first_and_filters_drafts_and_empty_releases(self):
        from cpa_manager.backends import github as generic_backend
        repo = "https://github.com/owner/a"
        def published(tag, **extra):
            return dict(tag_name=tag, body="", assets=[{"name": "tool-x64.zip",
                        "browser_download_url": repo + "/releases/download/" + tag + "/tool-x64.zip"}], **extra)
        latest = published("v2")
        listing = [published("v3-beta", prerelease=True), latest, published("draft", draft=True),
                   {"tag_name": "empty", "assets": []}, published("v1")]
        with patch("cpa_manager.backends.github.network"), patch("cpa_manager.backends.github.read_text",
                side_effect=[json.dumps(latest), json.dumps(listing)]):
            catalog = generic_backend.release_catalog(repo, "")
        self.assertEqual([r["tag"] for r in catalog], ["v2", "v3-beta", "v1"])

    def test_cached_catalog_survives_switch_and_page_recreation(self):
        release = {"repository": self.profiles[0]["repository"], "tag": "v2", "notes": "",
                   "assets": [{"name": "tool.zip", "url": "https://github.com/owner/a/releases/download/v2/tool.zip", "size": 1024}]}
        self.page.events.put(("catalog", [release]))
        self.page.poll()
        self.page.selector.current(1)
        self.page.select()
        self.page.selector.current(0)
        self.page.select()
        self.flush_timer()
        self.page.check.assert_not_called()
        self.assertEqual(self.page.release["tag"], "v2")
        self.assertEqual(self.page.cache.get(self.profiles[0]["repository"])[0]["tag"], "v2")
        self.assertNotIn("release_catalog", self.profiles[0])
        restored = PortablePage(self.page.app, ttk.Notebook(self.window), self.root)
        self.assertEqual(restored.release["tag"], "v2")
        self.assertEqual(restored.table.set("0", "size"), "1.00 KB")

    def test_manual_check_refreshes_despite_cached_catalog(self):
        self.page.catalog = [{"tag": "v1"}]
        self.page.app.proxy_url = lambda: ""
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=self.release_catalog) as fetch:
            PortablePage.check(self.page)
            self.wait_for_check()
        fetch.assert_called_once_with(self.profiles[0]["repository"], "")

    def test_row_check_bypasses_cache_and_bulk_check_reuses_updated_catalog(self):
        from cpa_manager.backends import github
        self.page.app.proxy_url = lambda: ""
        github.clear_catalog_cache()
        self.addCleanup(github.clear_catalog_cache)
        for prerelease in (False, True):
            with self.subTest(include_prerelease=prerelease):
                self.page.app.include_prerelease = prerelease
                for profile in self.profiles[:2]:
                    old = self.release_catalog(profile["repository"])[1:]
                    github.set_cached_catalog(profile["repository"], old, include_prerelease=prerelease)
                repo = self.profiles[0]["repository"]
                latest = self.release_catalog(repo)[0]
                with patch.object(github, "releases", return_value=latest) as request, \
                     patch.object(github, "network"), patch.object(github, "read_text", return_value="[]"):
                    PortablePage.check(self.page, all_rows=True)
                    self.wait_for_check()
                    request.assert_not_called()
                    self.assertEqual(self.profiles[0]["latest_version"], "v1")
                    for count in (1, 2):
                        PortablePage.check(self.page)
                        self.wait_for_check()
                        self.assertEqual(request.call_count, count)
                    self.assertEqual(github.get_cached_catalog(repo, include_prerelease=prerelease), [latest])
                    self.assertEqual(self.page.cache.get(repo, include_prerelease=prerelease), [latest])
                    PortablePage.check(self.page, all_rows=True)
                    self.wait_for_check()
                    self.assertEqual(request.call_count, 2)
                    self.assertEqual(self.profiles[0]["latest_version"], "v2")

    def test_failed_row_check_preserves_successful_cached_catalog(self):
        from cpa_manager.backends import github
        self.page.app.proxy_url = lambda: ""
        github.clear_catalog_cache()
        self.addCleanup(github.clear_catalog_cache)
        for profile in self.profiles[:2]:
            old = self.release_catalog(profile["repository"])[1:]
            github.set_cached_catalog(profile["repository"], old)
            self.page.apply_catalog(profile, old)
        with patch.object(github, "releases", side_effect=RuntimeError("network unavailable")) as request:
            PortablePage.check(self.page)
            self.wait_for_check()
            request.assert_called_once()
            self.assertIn("network unavailable", self.page.status.get())
            PortablePage.check(self.page, all_rows=True)
            self.wait_for_check()
            request.assert_called_once()
        self.assertEqual(self.profiles[0]["latest_version"], "v1")
        self.assertEqual(self.page.cache.get(self.profiles[0]["repository"])[0]["tag"], "v1")

    def test_all_portable_columns_are_centered(self):
        self.assertNotIn("latest", self.page.table["columns"])
        for column in self.page.table["columns"]:
            self.assertEqual(str(self.page.table.column(column, "anchor")), "center")
            self.assertEqual(str(self.page.table.heading(column, "anchor")), "center")

    def test_external_install_record_change_invalidates_local_version_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            self.page.variables["directory"].set(directory)
            self.page.persist()
            metadata = Path(directory) / ".github-install.json"
            repo = self.profiles[0]["repository"]
            metadata.write_text(json.dumps({"repository": repo, "version": "v1"}), encoding="utf-8")
            self.page.update_labels(self.profiles[0])
            self.assertEqual(self.page.table.set("0", "local"), "v1")
            metadata.write_text(json.dumps({"repository": repo, "version": "v2-longer"}), encoding="utf-8")
            self.page.select(index=1)
            self.page.select(index=0)
            self.assertEqual(self.page.table.set("0", "local"), "v2-longer")
            metadata.unlink()
            self.page.update_labels(self.profiles[0])
            self.assertEqual(self.page.table.set("0", "local"), "尚无记录")
            self.page.check.assert_not_called()

    def test_recreated_page_uses_catalog_instead_of_stale_latest_scalar(self):
        release = {"repository": self.profiles[0]["repository"], "tag": "v2", "notes": "",
                   "assets": [{"name": "tool.zip", "url": "https://github.com/owner/a/releases/download/v2/tool.zip"}]}
        self.page.cache.put(release["repository"], [release])
        self.profiles[0]["latest_version"] = "v1"
        restored = PortablePage(self.page.app, ttk.Notebook(self.window), self.root)
        self.assertEqual(next(p for p in restored.app.custom_profiles if p["id"] == "0")["latest_version"], "v2")

    def release_catalog(self, repository, *_):
        return [{"repository": repository, "tag": tag, "notes": "",
                 "assets": [{"name": f"tool-windows-x64-{tag}.zip", "size": 1024,
                             "url": repository + f"/releases/download/{tag}/tool.zip"}]}
                for tag in ("v2", "v1")]

    def wait_for_check(self):
        limit = time.monotonic() + 5
        while (self.page.checking or self.page.pending_downloads) and time.monotonic() < limit:
            self.page.poll()
            time.sleep(0.01)
        self.assertFalse(self.page.checking or self.page.pending_downloads)

    def test_check_buttons_explicitly_target_all_or_one_row(self):
        self.assertEqual(self.page.row_actions.actions[0][0], "check")
        self.page.check_all_button.invoke()
        self.page.check.assert_called_once_with(all_rows=True)
        self.page.check.reset_mock()
        self.page.run_row_action("1", "check")
        self.page.check.assert_called_once_with()
        self.assertIs(self.page.profile, self.profiles[1])

    @patch("cpa_manager.backends.github.windows_architecture", return_value="amd64")
    def test_all_check_selects_latest_version_and_package_without_changing_selected_row(self, _architecture):
        self.page.app.proxy_url = lambda: ""
        for profile in self.profiles[:2]:
            profile.update(selected_version="v1", selected_asset="tool-windows-x64-v1.zip")
            self.page.cache.put(profile["repository"], self.release_catalog(profile["repository"])[1:])
        selected = self.page.profile
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=self.release_catalog) as fetch, \
             patch("cpa_manager.ui.pages.portable.backend.install") as install:
            PortablePage.check(self.page, all_rows=True)
            self.assertEqual(str(self.page.check_all_button["state"]), "normal")
            self.wait_for_check()
        self.assertEqual([call.args[0] for call in fetch.call_args_list], [p["repository"] for p in self.profiles[:2]])
        install.assert_not_called()
        self.assertIs(self.page.profile, selected)
        for profile in self.profiles[:2]:
            self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == profile["id"])["latest_version"], "v2")
            self.assertEqual(profile["selected_version"], "v2")
            self.assertEqual(self.page.table.set(profile["id"], "version"), "v2")
            self.assertEqual(profile["selected_asset"], "tool-windows-x64-v2.zip")
            self.assertEqual(self.page.cache.get(profile["repository"])[0]["tag"], "v2")
        self.assertIn("成功 2，失败 0，跳过 1", self.page.status.get())
        self.assertEqual(str(self.page.check_all_button["state"]), "normal")

    @patch("cpa_manager.backends.github.windows_architecture", return_value="amd64")
    def test_single_check_replaces_manual_older_version_with_latest(self, _architecture):
        self.page.app.proxy_url = lambda: ""
        self.page.apply_catalog(self.profiles[0], self.release_catalog(self.profiles[0]["repository"]))
        self.page.inline_commit("0", "version", "v1")
        self.assertEqual(self.profiles[0]["selected_version"], "v1")
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=self.release_catalog), \
             patch("cpa_manager.ui.pages.portable.backend.install") as install:
            PortablePage.check(self.page)
            self.wait_for_check()
        self.assertEqual(self.profiles[0]["selected_version"], "v2")
        self.assertEqual(self.profiles[0]["selected_asset"], "tool-windows-x64-v2.zip")
        self.assertEqual(self.page.version.get(), "v2")
        self.assertEqual(self.page.release["tag"], "v2")
        install.assert_not_called()

    def test_all_check_continues_after_failure_and_keeps_previous_cached_version(self):
        self.page.app.proxy_url = lambda: ""
        previous = self.release_catalog(self.profiles[0]["repository"])[1:]
        self.page.apply_catalog(self.profiles[0], previous)
        def fetch(repository, proxy):
            if repository == self.profiles[0]["repository"]:
                raise OSError("网络失败")
            return self.release_catalog(repository)
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=fetch):
            PortablePage.check(self.page, all_rows=True)
            self.wait_for_check()
        self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == "0")["latest_version"], "v1")
        self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == "1")["latest_version"], "v2")
        self.assertEqual(self.page.cache.get(self.profiles[0]["repository"]), previous)
        self.assertIn("成功 1，失败 1，跳过 1", self.page.status.get())
        self.assertIn("网络失败", self.page.log.get("1.0", "end"))

    def test_all_check_cancellation_stops_remaining_rows_and_drops_inflight_result(self):
        import threading
        entered, finish = threading.Event(), threading.Event()
        self.page.app.proxy_url = lambda: ""
        self.page.tasks.limits["check"] = 1
        def fetch(repository, proxy):
            entered.set()
            if not finish.wait(5):
                raise TimeoutError("Test did not release check")
            return self.release_catalog(repository)
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=fetch) as fetch_mock:
            try:
                PortablePage.check(self.page, all_rows=True)
                self.assertTrue(entered.wait(5))
                self.page.request_stop()
            finally:
                finish.set()
            self.wait_for_check()
        self.assertEqual(fetch_mock.call_count, 1)
        self.assertFalse(self.page.row_catalogs)
        self.assertIn("已取消 2 项", self.page.status.get())

    def test_single_check_only_refreshes_target_row(self):
        self.page.app.proxy_url = lambda: ""
        self.page.select(index=1)
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=self.release_catalog) as fetch:
            PortablePage.check(self.page)
            self.wait_for_check()
        fetch.assert_called_once_with(self.profiles[1]["repository"], "")
        self.assertNotIn("latest_version", self.profiles[0])
        self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == "1")["latest_version"], "v2")

    def test_checked_catalog_for_changed_or_removed_row_is_ignored(self):
        self.page.events.put(("checked_catalog", ("1", "https://github.com/owner/old", self.release_catalog("https://github.com/owner/old"))))
        self.page.events.put(("checked_catalog", ("missing", self.profiles[1]["repository"], self.release_catalog(self.profiles[1]["repository"]))))
        self.page.poll()
        self.assertNotIn("latest_version", self.profiles[1])
        self.assertFalse(self.page.row_catalogs)

    def test_async_check_survives_row_switch_and_leaves_other_rows_available(self):
        import threading
        entered, finish = threading.Event(), threading.Event()
        self.page.app.proxy_url = lambda: ""
        def fetch(repo, proxy):
            entered.set()
            finish.wait(5)
            return self.release_catalog(repo)
        with patch("cpa_manager.ui.pages.portable.github.release_catalog", side_effect=fetch):
            try:
                PortablePage.check(self.page)
                self.assertTrue(entered.wait(5))
                self.assertFalse(self.page.busy)
                self.assertEqual(str(self.page.check_all_button["state"]), "normal")
                self.assertFalse(self.page.row_actions.enabled("0", "check"))
                self.assertTrue(self.page.row_actions.enabled("1", "check"))
                self.page.select(index=1)
                self.page.variables["preserve"].set("data")
                self.assertTrue(self.page.persist())
            finally:
                finish.set()
            self.wait_for_check()
        self.assertIs(self.page.profile, self.profiles[1])
        self.assertEqual(next(p for p in self.page.app.custom_profiles if p["id"] == "0")["latest_version"], "v2")
        self.assertNotIn("latest_version", self.profiles[1])
        self.assertEqual(self.profiles[1]["preserve"], "data")

    def test_download_queue_is_shared_between_pages_and_keeps_each_install_target(self):
        import threading
        from cpa_manager.ui.pages.installer import InstallerPage
        from cpa_manager.backends import installer
        entered, finish = threading.Event(), threading.Event()
        app = self.page.app
        app.proxy_url = lambda: ""
        app.installer_profiles = [{"id": "installer", "name": "Installer", "repository": "https://github.com/owner/setup",
                                   "selected_asset": "setup.exe", "release": {"tag": "v2", "assets": [{"name": "setup.exe"}]}, "history": []}]
        app.installer_download_directory = str(self.root / "downloads")
        order = []
        def prepare(profile, directory, proxy, report, control):
            order.append("installer")
            entered.set()
            if not finish.wait(5):
                raise TimeoutError("Test did not release installer download")
            return profile, self.root / "fake-setup.exe"
        def install(release, asset, target, preserve, proxy, report, control):
            order.append((target, preserve))
        with patch("cpa_manager.ui.pages.installer.scan_installed", return_value=[]), \
             patch("cpa_manager.backends.github.windows_architecture", return_value="amd64"), \
             patch.object(installer, "prepare", side_effect=prepare), \
             patch("cpa_manager.ui.pages.installer.os.startfile"), \
             patch("cpa_manager.ui.pages.portable.backend.install", side_effect=install), \
             patch("cpa_manager.ui.pages.portable.messagebox.askyesno", return_value=True):
            other = InstallerPage(app, ttk.Notebook(self.window))
            other.table.selection_set("installer")
            try:
                other.run("install")
                self.assertTrue(entered.wait(5))
                for index in (0, 1):
                    self.page.select(index=index)
                    self.page.variables["directory"].set(str(self.root / str(index)))
                    self.page.variables["preserve"].set(f"data-{index}")
                    self.page.persist()
                    self.page.apply_catalog(self.profiles[index], self.release_catalog(self.profiles[index]["repository"]))
                    self.page.install()
                self.assertEqual(order, ["installer"])
                self.assertEqual(len(app.software_tasks.jobs), 3)
                self.page.select(index=2)
                self.assertTrue(all(not job.control.is_set() for job in app.software_tasks.jobs.values()))
            finally:
                finish.set()
            limit = time.monotonic() + 5
            while app.software_tasks.jobs and time.monotonic() < limit:
                self.page.poll()
                time.sleep(0.01)
            self.assertFalse(app.software_tasks.jobs)
        self.assertEqual(order, ["installer", (self.root / "0", "data-0"), (self.root / "1", "data-1")])
        self.assertIs(self.page.profile, self.profiles[2])

    def test_portable_library_adds_selected_directory_and_source_without_fetching(self):
        self.page.app.proxy_url = lambda: ""
        self.page.open_software_library()
        library = self.page.software_library
        entry = next(entry for entry in library.entries if entry["name"] == "Rufus")
        with patch("cpa_manager.ui.pages.portable.filedialog.askdirectory", return_value=str(self.root)) as choose:
            library.invoke(entry["id"], "add")
            library.invoke(entry["id"], "add")
        choose.assert_called_once()
        self.assertEqual(len(self.profiles), 4)
        self.assertEqual(self.page.profile["name"], "Rufus")
        self.assertEqual(self.page.profile["repository"], entry["repository"])
        self.assertEqual(self.page.profile["directory"], str(self.root))
        self.assertEqual(self.page.profile["mode"], "便携安装")
        self.assertIn("免安装软件列表", library.status.get())
        self.page.app.save.assert_called()
        self.page.check.assert_not_called()
        self.page.open_software_library()
        self.assertIs(self.page.software_library, library)

    def test_portable_library_cancel_and_failed_save_keep_original_rows_and_selection(self):
        self.page.app.proxy_url = lambda: ""
        self.page.open_software_library()
        entry = next(entry for entry in self.page.software_library.entries if entry["name"] == "Rufus")
        previous = self.page.profile
        self.page.persist()
        with patch("cpa_manager.ui.pages.portable.filedialog.askdirectory", return_value=""):
            self.assertFalse(self.page.add_library_entry(entry))
        self.assertEqual(len(self.profiles), 3)
        self.page.app.save.side_effect = OSError("locked")
        with patch("cpa_manager.ui.pages.portable.filedialog.askdirectory", return_value=str(self.root)):
            self.assertFalse(self.page.add_library_entry(entry))
        self.assertEqual(len(self.profiles), 3)
        self.assertEqual(len(self.page.table.get_children()), 3)
        self.assertIs(self.page.profile, previous)
        self.assertFalse(self.page.contains_repository(entry["repository"]))
        self.assertIn("自动保存失败", self.page.save_status.get())


    def test_empty_repository_is_normal_and_direct_editable_and_relocks_when_filled(self):
        # Index 2 is "Empty" with empty repository
        self.page.select(index=2)
        entry = self.page.repository_entry
        self.assertEqual(str(entry.cget("state")), "normal")
        self.page.variables["repository"].set("https://github.com/owner/c")
        self.page.finish_repository_edit()
        self.assertEqual(str(entry.cget("state")), "readonly")
        self.assertEqual(self.profiles[2]["repository"], "https://github.com/owner/c")
        self.page.edit_repository()
        self.assertEqual(str(entry.cget("state")), "normal")
        self.page.variables["repository"].set("")
        self.page.finish_repository_edit()
        self.assertEqual(str(entry.cget("state")), "normal")

    def test_preserve_entry_normal_when_empty_and_readonly_when_has_value(self):
        self.page.select(index=0)
        entry = self.page.preserve_entry
        self.assertEqual(str(entry.cget("state")), "normal")
        self.page.variables["preserve"].set("config.yaml;data")
        self.page.finish_preserve_edit()
        self.assertEqual(str(entry.cget("state")), "readonly")
        self.assertEqual(self.profiles[0]["preserve"], "config.yaml;data")
        self.page.edit_preserve()
        self.assertEqual(str(entry.cget("state")), "normal")
        self.page.variables["preserve"].set("")
        self.page.finish_preserve_edit()
        self.assertEqual(str(entry.cget("state")), "normal")

    def test_choose_portable_reads_github_install_json_configuration(self):
        import json
        app_dir = self.root / "app-with-metadata"
        app_dir.mkdir(parents=True, exist_ok=True)
        meta_content = {
            "repository": "https://github.com/chen08209/FlClash",
            "version": "v0.9.1",
            "asset": "FlClash-0.9.1-windows-amd64.zip"
        }
        (app_dir / ".github-install.json").write_text(json.dumps(meta_content), encoding="utf-8")

        self.page.choose_portable(str(app_dir))
        profile = self.page.profile
        self.assertEqual(profile["repository"], "https://github.com/chen08209/FlClash")
        self.assertEqual(profile["local_version"], "v0.9.1")
        self.assertEqual(profile["selected_asset"], "FlClash-0.9.1-windows-amd64.zip")
        self.assertEqual(str(self.page.repository_entry.cget("state")), "readonly")

    def test_choose_portable_without_github_install_json_leaves_repository_empty_and_normal(self):
        app_dir = self.root / "app-without-metadata"
        app_dir.mkdir(parents=True, exist_ok=True)

        self.page.choose_portable(str(app_dir))
        profile = self.page.profile
        self.assertEqual(profile["repository"], "")
        self.assertEqual(str(self.page.repository_entry.cget("state")), "normal")


if __name__ == "__main__":
    unittest.main()

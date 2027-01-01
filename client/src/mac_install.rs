//! The renderer supplies neither the install path nor the path of an executable.
//! Only update the running, normally installed bundle. Stage on the same volume
//! so a failed copy or swap never leaves a partially installed application.
use crate::{err, Result};
use nix::libc;
use sha2::{Digest, Sha256};
use std::{
    ffi::CString,
    fs,
    io::Read,
    os::unix::{ffi::OsStrExt, fs::MetadataExt},
    path::{Path, PathBuf},
    process::{Command, Stdio},
};
use tauri::{AppHandle, Manager};
use tempfile::{Builder, TempDir};

const BUNDLE: &str = "PiLite.app";
const BINARY: &str = "Contents/MacOS/pilite";
pub const IDENTIFIER: &str = "com.songccrock.pilite.desktop";

pub fn show_error(detail: &str) {
    extern "C" {
        fn pilite_install_error(message: *const std::ffi::c_char);
    }
    eprintln!("PiLite: {detail}");
    if let Ok(message) = CString::new(format!("操作失败，请在访达中检查应用及目录权限。\nCheck the app and folder permissions in Finder.\n\n{detail}")) {
        unsafe { pilite_install_error(message.as_ptr()) };
    }
}

fn installed_bundle(exe: &Path, home: &Path) -> Result<PathBuf> {
    for parent in [PathBuf::from("/Applications"), home.join("Applications")] {
        let bundle = parent.join(BUNDLE);
        if exe == bundle.join(BINARY) && exe.canonicalize().is_ok_and(|p| p == exe) {
            return Ok(bundle);
        }
    }
    Err("mac-location".into())
}

pub fn location(app: &AppHandle) -> Result<PathBuf> {
    installed_bundle(
        &std::env::current_exe().map_err(err)?,
        &app.path().home_dir().map_err(err)?,
    )
}

pub fn identity(dir: &Path) -> Result<(u64, u64)> {
    let meta = dir.symlink_metadata().map_err(err)?;
    if !meta.is_dir() || dir.canonicalize().map_err(err)? != dir {
        return Err("Invalid application directory".into());
    }
    Ok((meta.dev(), meta.ino()))
}

fn check_binary(path: &Path) -> Result<()> {
    let meta = path.symlink_metadata().map_err(err)?;
    if !meta.is_file() || meta.mode() & 0o111 == 0 || path.canonicalize().map_err(err)? != path {
        return Err("Invalid executable".into());
    }
    // Release assets contain thin 64-bit Mach-O binaries. No Xcode/lipo dependency.
    let mut header = [0; 8];
    fs::File::open(path)
        .and_then(|mut f| f.read_exact(&mut header))
        .map_err(err)?;
    let cpu: u32 = if cfg!(target_arch = "aarch64") {
        0x0100000c
    } else {
        0x01000007
    };
    if header[..4] != 0xfeedfacfu32.to_le_bytes() || header[4..] != cpu.to_le_bytes() {
        return Err("Wrong application architecture".into());
    }
    Ok(())
}

fn checked(cmd: &mut Command) -> Result<()> {
    let status = cmd
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .status()
        .map_err(err)?;
    if !status.success() {
        return Err(format!("{:?}: {status}", cmd.get_program()));
    }
    Ok(())
}

fn verify_app(bundle: &Path, version: &str) -> Result<[u8; 32]> {
    identity(bundle)?;
    for (key, expected) in [
        ("CFBundleIdentifier", IDENTIFIER),
        ("CFBundleExecutable", "pilite"),
        ("CFBundleShortVersionString", version),
    ] {
        let output = Command::new("/usr/bin/plutil")
            .args(["-extract", key, "raw", "-o", "-"])
            .arg(bundle.join("Contents/Info.plist"))
            .output()
            .map_err(err)?;
        if !output.status.success()
            || String::from_utf8_lossy(&output.stdout).trim_end() != expected
        {
            return Err(format!("Unexpected {key}"));
        }
    }
    check_binary(&bundle.join(BINARY))?;
    check_binary(&bundle.join("Contents/Resources/runtime/node"))?;
    checked(
        Command::new("/usr/bin/codesign")
            .args(["--verify", "--deep", "--strict"])
            .arg(bundle),
    )?;
    // A new ad hoc signature is not an identity. Pin the signed executable
    // (which seals CodeResources) to the copy from the SHA-verified image.
    let mut binary = fs::File::open(bundle.join(BINARY)).map_err(err)?;
    let mut hash = Sha256::new();
    let mut bytes = [0; 64 * 1024];
    loop {
        let n = binary.read(&mut bytes).map_err(err)?;
        if n == 0 {
            break;
        }
        hash.update(&bytes[..n]);
    }
    Ok(hash.finalize().into())
}

fn copy_image(image: &Path, target: &Path) -> Result<()> {
    let mount = Builder::new()
        .prefix("PiLite-mount-")
        .tempdir()
        .map_err(err)?;
    checked(
        Command::new("/usr/bin/hdiutil")
            .args([
                "attach",
                "-readonly",
                "-nobrowse",
                "-noautoopen",
                "-mountpoint",
            ])
            .arg(mount.path())
            .arg(image),
    )?;
    let source = mount.path().join(BUNDLE);
    let copied = if source.symlink_metadata().is_ok_and(|m| m.is_dir()) {
        checked(Command::new("/usr/bin/ditto").arg(source).arg(target))
    } else {
        Err("Missing application in DMG".into())
    };
    // Always detach, even if ditto failed. Never recursively clean a live mount.
    if let Err(e) = checked(
        Command::new("/usr/bin/hdiutil")
            .arg("detach")
            .arg(mount.path()),
    ) {
        let _ = mount.keep();
        return Err(e);
    }
    copied
}

fn swap(a: &Path, b: &Path) -> Result<()> {
    let a = CString::new(a.as_os_str().as_bytes()).map_err(err)?;
    let b = CString::new(b.as_os_str().as_bytes()).map_err(err)?;
    // Both NUL-terminated paths stay alive for this atomic, same-volume exchange.
    if unsafe { libc::renamex_np(a.as_ptr(), b.as_ptr(), libc::RENAME_SWAP) } != 0 {
        return Err(std::io::Error::last_os_error().to_string());
    }
    Ok(())
}

pub struct Prepared {
    installed: PathBuf,
    original: (u64, u64),
    stage: TempDir,
    version: String,
    seal: [u8; 32],
}

impl Prepared {
    pub fn prepare(installed: PathBuf, image: &Path, version: String) -> Result<Self> {
        let original = identity(&installed)?;
        let stage = Builder::new()
            .prefix(".PiLite-update-")
            .permissions(std::os::unix::fs::PermissionsExt::from_mode(0o700))
            .tempdir_in(installed.parent().ok_or("Missing parent")?)
            .map_err(|_| "mac-location")?;
        let target = stage.path().join(BUNDLE);
        copy_image(image, &target)?;
        let seal = verify_app(&target, &version)?;
        Ok(Self {
            installed,
            original,
            stage,
            version,
            seal,
        })
    }

    pub fn install(self, restart: bool) -> Result<()> {
        let target = self.stage.path().join(BUNDLE);
        // "Later" may have left the staged copy on disk for hours.
        if verify_app(&target, &self.version)? != self.seal {
            return Err("Staged application changed".into());
        }
        self.exchange(|path| {
            if restart {
                checked(Command::new("/usr/bin/open").arg("-n").arg(path))?;
            }
            Ok(())
        })
    }

    fn exchange(self, launch: impl FnOnce(&Path) -> Result<()>) -> Result<()> {
        if identity(&self.installed)? != self.original {
            return Err("Installed application changed".into());
        }
        let target = self.stage.path().join(BUNDLE);
        swap(&self.installed, &target)?;
        if let Err(e) = launch(&self.installed) {
            if swap(&self.installed, &target).is_err() {
                let backup = self.stage.keep();
                return Err(format!("{e}\nPrevious version: {}", backup.display()));
            }
            return Err(e);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> (TempDir, Prepared) {
        let root = tempfile::tempdir().unwrap();
        let home = root.path().canonicalize().unwrap();
        let installed = home.join("Applications").join(BUNDLE);
        let exe = installed.join(BINARY);
        fs::create_dir_all(exe.parent().unwrap()).unwrap();
        fs::write(&exe, "old").unwrap();
        assert_eq!(installed_bundle(&exe, &home).unwrap(), installed);
        assert!(installed_bundle(&exe, &home.join("other")).is_err());
        let stage = tempfile::tempdir_in(&home).unwrap();
        let next = stage.path().join(BUNDLE).join(BINARY);
        fs::create_dir_all(next.parent().unwrap()).unwrap();
        fs::write(next, "new").unwrap();
        let original = identity(&installed).unwrap();
        (
            root,
            Prepared {
                installed,
                stage,
                original,
                version: "0.0.0".into(),
                seal: [0; 32],
            },
        )
    }
    #[test]
    fn atomic_exchange_and_rollback() {
        for success in [true, false] {
            let (_root, pending) = fixture();
            let exe = pending.installed.join(BINARY);
            let result = pending.exchange(|path| {
                assert_eq!(fs::read(path.join(BINARY)).unwrap(), b"new");
                if success {
                    Ok(())
                } else {
                    Err("launch failed".into())
                }
            });
            assert_eq!(result.is_ok(), success);
            assert_eq!(
                fs::read(exe).unwrap(),
                if success { b"new" } else { b"old" }
            );
        }
    }
    #[test]
    fn changed_install_and_invalid_bundle_are_never_replaced() {
        let (_root, pending) = fixture();
        let path = pending.installed.clone();
        assert!(pending.install(false).is_err());
        assert_eq!(fs::read(path.join(BINARY)).unwrap(), b"old");
        let (_root, pending) = fixture();
        fs::rename(&pending.installed, pending.installed.with_extension("bak")).unwrap();
        fs::create_dir(&pending.installed).unwrap();
        assert!(pending.exchange(|_| panic!("must not launch")).is_err());
    }
    #[test]
    #[ignore = "requires a packaged DMG; swaps only a disposable test installation"]
    fn packaged_update() {
        let image = PathBuf::from(std::env::var_os("PILITE_TEST_DMG").unwrap());
        let (_root, pending) = fixture();
        let installed = pending.installed.clone();
        drop(pending);
        let version = env!("CARGO_PKG_VERSION");
        let pending = Prepared::prepare(installed.clone(), &image, version.into()).unwrap();
        assert_eq!(fs::read(installed.join(BINARY)).unwrap(), b"old");
        pending.install(false).unwrap();
        verify_app(&installed, version).unwrap();
        assert!(verify_app(&installed, "wrong").is_err());
    }
}

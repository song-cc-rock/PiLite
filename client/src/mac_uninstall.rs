//! Uninstall is initiated by the settings button, confirmed in AppKit and
//! completed only after shutdown. No webview IPC accepts a filesystem path.
use crate::{err, mac_install, Result};
use std::{
    path::{Path, PathBuf},
    sync::OnceLock,
};
use tauri::{AppHandle, Manager};

struct Plan {
    bundle: PathBuf,
    original: (u64, u64),
    data: Option<Vec<PathBuf>>,
}
static REQUEST: OnceLock<Plan> = OnceLock::new();

// Only app-owned locations, never a path from settings, chat-root.json or
// projects.json. In particular, the user's custom storage and ~/.pi are not ours.
fn private_data(home: &Path, protected: &[PathBuf]) -> Result<Vec<PathBuf>> {
    let library = home.join("Library");
    let mut paths = Vec::new();
    for name in ["Application Support", "WebKit", "Caches"] {
        let path = library.join(name).join(mac_install::IDENTIFIER);
        if !path.try_exists().map_err(err)? {
            continue;
        }
        mac_install::identity(&path)?;
        if protected.iter().any(|p| p.starts_with(&path)) {
            return Err("mac-protected".into());
        }
        paths.push(path);
    }
    Ok(paths)
}

pub fn request(app: &AppHandle, language: &str) -> Result<bool> {
    extern "C" {
        fn pilite_confirm_uninstall(language: i32) -> i32;
    }
    let bundle = mac_install::location(app)?;
    let original = mac_install::identity(&bundle)?;
    let lang = match language {
        "en" => 1,
        "zh-TW" => 2,
        _ => 0,
    };
    let data = match unsafe { pilite_confirm_uninstall(lang) } {
        1 => None,
        2 => {
            let home = app.path().home_dir().map_err(err)?;
            let mut protected: Vec<_> = crate::PROJECTS
                .lock()
                .map_err(err)?
                .iter()
                .cloned()
                .collect();
            if let Some(root) = crate::storage::initialized() {
                if root != app.path().app_data_dir().map_err(err)? {
                    protected.push(root.into());
                }
            }
            Some(private_data(&home, &protected)?)
        }
        -1 => return Err("mac-in-use".into()),
        _ => return Ok(false),
    };
    REQUEST
        .set(Plan {
            bundle,
            original,
            data,
        })
        .map_err(|_| "mac-in-use")?;
    Ok(true)
}

pub fn pending() -> bool {
    REQUEST.get().is_some()
}

impl Plan {
    fn perform(
        &self,
        recycle: impl Fn(&Path) -> Result<()>,
        forget: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        if mac_install::identity(&self.bundle)? != self.original {
            return Err("Installed application changed".into());
        }
        // If macOS refuses to move the app, do not touch its data or key.
        recycle(&self.bundle)?;
        if let Some(paths) = &self.data {
            for path in paths {
                if path.try_exists().map_err(err)? {
                    mac_install::identity(path)?;
                    recycle(path)?;
                }
            }
            forget()?;
        }
        Ok(())
    }
}

pub fn finish() {
    if let Some(plan) = REQUEST.get() {
        if let Err(e) = plan.perform(crate::recycle, crate::secrets::forget) {
            mac_install::show_error(&e);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{cell::RefCell, fs};

    #[test]
    fn only_confirmed_app_data_is_in_scope_and_symlinks_are_rejected() {
        let tmp = tempfile::tempdir().unwrap();
        let home = tmp.path().canonicalize().unwrap();
        let base = home
            .join("Library/Application Support")
            .join(mac_install::IDENTIFIER);
        fs::create_dir_all(&base).unwrap();
        let external = home.join("my project");
        fs::create_dir(&external).unwrap();
        fs::write(
            base.join("chat-root.json"),
            external.as_os_str().as_encoded_bytes(),
        )
        .unwrap();
        assert_eq!(
            private_data(&home, &[external.clone()]).unwrap(),
            [base.clone()]
        );
        assert!(private_data(&home, &[base.join("project")]).is_err());
        let link = home.join("Library/Caches").join(mac_install::IDENTIFIER);
        fs::create_dir_all(link.parent().unwrap()).unwrap();
        std::os::unix::fs::symlink(&external, link).unwrap();
        assert!(private_data(&home, &[]).is_err());
    }

    #[test]
    fn keep_is_default_and_failed_uninstall_never_forgets_key() {
        let root = tempfile::tempdir().unwrap();
        let bundle = root.path().canonicalize().unwrap();
        let mut plan = Plan {
            original: mac_install::identity(&bundle).unwrap(),
            bundle,
            data: None,
        };
        let moved = RefCell::new(Vec::new());
        let record = |p: &Path| {
            moved.borrow_mut().push(p.to_owned());
            Ok(())
        };
        plan.perform(record, || panic!("must retain key")).unwrap();
        assert_eq!(moved.borrow().len(), 1);
        let data = plan.bundle.join("data");
        fs::create_dir(&data).unwrap();
        plan.data = Some(vec![data]);
        assert!(plan
            .perform(|_| Err("denied".into()), || panic!("must retain key"))
            .is_err());
        plan.perform(record, || {
            assert_eq!(moved.borrow().len(), 3);
            Ok(())
        })
        .unwrap();
    }
}

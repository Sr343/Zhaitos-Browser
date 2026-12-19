//! Estado de sesion (pestanas) con limites estrictos y serializacion JSON versionada.
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

use crate::Status;

pub const MAX_TABS: usize = 500;
pub const MAX_URL_LEN: usize = 8192;
pub const MAX_TITLE_LEN: usize = 1024;
pub const MAX_SNAPSHOT_BYTES: usize = 8 * 1024 * 1024;
pub const SNAPSHOT_VERSION: u32 = 1;

pub const FLAG_PINNED: u32 = 1;
pub const FLAG_MUTED: u32 = 2;
pub const FLAG_DISCARDED: u32 = 4;
const FLAG_MASK: u32 = FLAG_PINNED | FLAG_MUTED | FLAG_DISCARDED;

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct TabState {
    pub id: u64,
    pub url: String,
    pub title: String,
    #[serde(default)] pub pinned: bool,
    #[serde(default)] pub muted: bool,
    #[serde(default)] pub discarded: bool,
}

#[derive(Debug, Serialize, Deserialize)]
struct Snapshot { version: u32, active: Option<u64>, tabs: Vec<TabState> }

#[derive(Debug, Default)]
pub struct Session { tabs: Vec<TabState>, active: Option<u64>, next_id: u64 }

fn check_text(url: &str, title: &str) -> Result<(), Status> {
    if url.len() > MAX_URL_LEN || title.len() > MAX_TITLE_LEN { return Err(Status::LimitExceeded); }
    // Fase 11: una URL con saltos de linea u otros controles no se restaura nunca.
    if url.chars().any(char::is_control) { return Err(Status::InvalidArgument); }
    Ok(())
}

impl Session {
    pub fn new() -> Self { Self { next_id: 1, ..Default::default() } }
    pub fn len(&self) -> usize { self.tabs.len() }
    pub fn is_empty(&self) -> bool { self.tabs.is_empty() }
    pub fn active(&self) -> Option<u64> { self.active }
    pub fn tabs(&self) -> &[TabState] { &self.tabs }

    fn find_mut(&mut self, id: u64) -> Result<&mut TabState, Status> {
        self.tabs.iter_mut().find(|t| t.id == id).ok_or(Status::NotFound)
    }

    pub fn open_tab(&mut self, url: &str, title: &str) -> Result<u64, Status> {
        check_text(url, title)?;
        if self.tabs.len() >= MAX_TABS { return Err(Status::LimitExceeded); }
        let id = self.next_id;
        self.next_id = self.next_id.checked_add(1).ok_or(Status::LimitExceeded)?;
        self.tabs.push(TabState { id, url: url.into(), title: title.into(), pinned: false, muted: false, discarded: false });
        if self.active.is_none() { self.active = Some(id); }
        Ok(id)
    }

    pub fn update(&mut self, id: u64, url: &str, title: &str) -> Result<(), Status> {
        check_text(url, title)?;
        let t = self.find_mut(id)?;
        t.url = url.into();
        t.title = title.into();
        Ok(())
    }

    pub fn set_flags(&mut self, id: u64, flags: u32) -> Result<(), Status> {
        if flags & !FLAG_MASK != 0 { return Err(Status::InvalidArgument); }
        let t = self.find_mut(id)?;
        t.pinned = flags & FLAG_PINNED != 0;
        t.muted = flags & FLAG_MUTED != 0;
        t.discarded = flags & FLAG_DISCARDED != 0;
        Ok(())
    }

    pub fn activate(&mut self, id: u64) -> Result<(), Status> {
        self.find_mut(id)?;
        self.active = Some(id);
        Ok(())
    }

    pub fn close(&mut self, id: u64) -> Result<(), Status> {
        let pos = self.tabs.iter().position(|t| t.id == id).ok_or(Status::NotFound)?;
        self.tabs.remove(pos);
        if self.active == Some(id) {
            self.active = self.tabs.get(pos).or_else(|| self.tabs.last()).map(|t| t.id);
        }
        Ok(())
    }

    pub fn to_json(&self) -> Result<Vec<u8>, Status> {
        let s = Snapshot { version: SNAPSHOT_VERSION, active: self.active, tabs: self.tabs.clone() };
        let v = serde_json::to_vec(&s).map_err(|_| Status::InvalidArgument)?;
        if v.len() > MAX_SNAPSHOT_BYTES { return Err(Status::LimitExceeded); }
        Ok(v)
    }

    /// Valida por completo antes de reemplazar: si algo falla, el estado actual no cambia.
    pub fn load_json(&mut self, json: &[u8]) -> Result<(), Status> {
        if json.len() > MAX_SNAPSHOT_BYTES { return Err(Status::LimitExceeded); }
        let s: Snapshot = serde_json::from_slice(json).map_err(|_| Status::InvalidArgument)?;
        if s.version != SNAPSHOT_VERSION || s.tabs.len() > MAX_TABS { return Err(Status::InvalidArgument); }
        let mut ids = HashSet::with_capacity(s.tabs.len());
        for t in &s.tabs {
            check_text(&t.url, &t.title)?;
            if t.id == 0 || t.id == u64::MAX || !ids.insert(t.id) { return Err(Status::InvalidArgument); }
        }
        let active = s.active.filter(|a| ids.contains(a)).or_else(|| s.tabs.first().map(|t| t.id));
        self.next_id = s.tabs.iter().map(|t| t.id).max().unwrap_or(0) + 1;
        self.tabs = s.tabs;
        self.active = active;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ciclo_completo() {
        let mut s = Session::new();
        let a = s.open_tab("https://a.com", "A").unwrap();
        let b = s.open_tab("https://b.com", "B").unwrap();
        s.set_flags(b, FLAG_PINNED | FLAG_MUTED).unwrap();
        s.activate(b).unwrap();
        let json = s.to_json().unwrap();
        let mut r = Session::new();
        r.load_json(&json).unwrap();
        assert_eq!(r.tabs(), s.tabs());
        assert_eq!(r.active(), Some(b));
        r.close(b).unwrap();
        assert_eq!(r.active(), Some(a));
        assert_eq!(r.open_tab("x", "y").unwrap(), b + 1);
    }

    #[test]
    fn limites_y_datos_invalidos() {
        let mut s = Session::new();
        assert_eq!(s.open_tab(&"u".repeat(MAX_URL_LEN + 1), ""), Err(Status::LimitExceeded));
        assert_eq!(s.set_flags(1, 0), Err(Status::NotFound));
        let id = s.open_tab("u", "t").unwrap();
        assert_eq!(s.set_flags(id, 64), Err(Status::InvalidArgument));
        let dup = br#"{"version":1,"active":null,"tabs":[{"id":1,"url":"a","title":""},{"id":1,"url":"b","title":""}]}"#;
        assert_eq!(s.load_json(dup), Err(Status::InvalidArgument));
        assert_eq!(s.len(), 1, "un import fallido no altera el estado");
        assert_eq!(s.load_json(b"{basura"), Err(Status::InvalidArgument));
        assert_eq!(s.open_tab("https://a.com/\r\nX", "t"), Err(Status::InvalidArgument));
    }
}

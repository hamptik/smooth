//! Optional sensor and local inference companion. Never block the shell on hardware or CUDA.
use crate::jobs::{Link, Msg};
use std::io::{BufRead, BufReader, Write};
use std::os::windows::process::CommandExt;
use std::process::{Command, Stdio};
use std::sync::mpsc::{channel, Sender};

#[derive(Default, Clone, serde::Deserialize)]
#[serde(default)]
pub struct Reading {
    pub cpu: Option<f32>,
    pub gpu: Option<f32>,
    pub load: Option<f32>,
    pub vram: Option<f32>,
    pub fps: Option<f32>,
    pub running: bool,
    pub status: String,
    pub model: String,
    pub tuning: [String; 3],
    pub options: [bool; 5],
}

pub fn start(link: Link, disabled: bool) -> Sender<String> {
    let (tx, rx) = channel::<String>();
    if disabled {
        return tx;
    }
    std::thread::spawn(move || {
        let Some(path) = std::env::current_exe().ok().and_then(|p| p.parent().map(|d| d.join("SmoothMonitor.exe"))) else { return };
        let Ok(mut child) = Command::new(path).creation_flags(0x08000000).stdin(Stdio::piped()).stdout(Stdio::piped()).spawn() else {
            link.send(Msg::Monitor(Reading { status: "SmoothMonitor.exe ?".into(), ..Default::default() }));
            return;
        };
        let mut input = child.stdin.take().unwrap();
        std::thread::spawn(move || {
            for msg in rx {
                if writeln!(input, "{msg}").is_err() {
                    break;
                }
            }
        });
        for line in BufReader::new(child.stdout.take().unwrap()).lines().map_while(Result::ok) {
            if let Ok(reading) = serde_json::from_str(&line) {
                link.send(Msg::Monitor(reading));
            }
        }
        let _ = child.wait();
        link.send(Msg::Monitor(Reading { status: "Offline".into(), ..Default::default() }));
    });
    tx
}

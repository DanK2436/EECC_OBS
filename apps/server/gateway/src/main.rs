//! Passerelle du serveur EECC.
//!
//!   eecc-gateway                    ouvre le serveur (Django doit tourner sur ce PC)
//!   eecc-gateway seal source cible  chiffre une copie
//!   eecc-gateway open source cible  déchiffre une copie

mod config;
mod defense;
mod files;
mod http;
mod live;
mod logs;
mod realtime;
mod seal;
mod util;

use std::path::Path;

fn serve() -> Result<(), String> {
    let config = config::load()?;
    logs::init(&config.data_dir);
    let runtime = tokio::runtime::Builder::new_multi_thread().enable_all().build().map_err(|e| e.to_string())?;
    runtime.block_on(http::run(config))
}

fn main() {
    let args: Vec<std::ffi::OsString> = std::env::args_os().skip(1).collect();
    let action = args.first().and_then(|a| a.to_str()).unwrap_or("serve");
    let result = match action {
        "serve" => serve(),
        "seal" | "open" if args.len() == 3 => seal::command(action, Path::new(&args[1]), Path::new(&args[2])),
        _ => Err("Usage : eecc-gateway [serve] | seal source cible | open source cible".into()),
    };
    if let Err(message) = result {
        logs::line(message);
        std::process::exit(1);
    }
}

#![cfg_attr(all(windows, feature = "gui"), windows_subsystem = "windows")]

#[cfg(windows)]
mod live;
#[cfg(windows)]
mod preview;
#[cfg(windows)]
mod uia;
#[cfg(windows)]
fn main() -> Result<(), Box<dyn std::error::Error>> {
    use chatgpt_desktop_tabs::{data_dir, RailState};
    use std::{
        thread,
        time::{Duration, Instant},
    };
    let args: Vec<String> = std::env::args().collect();
    match args.get(1).map(String::as_str){
        Some("--run")=>live::run(0,true,false)?,
        Some("--preview")=>preview::run(args.get(2).and_then(|s|s.parse().ok()).unwrap_or(15))?,
        Some("--integrated-test")|Some("--live-preview")|Some("--overlay-test")=>live::run(args.get(2).and_then(|s|s.parse().ok()).unwrap_or(45),args[1]=="--overlay-test",args[1]=="--integrated-test")?,
        Some("--probe")|Some("--benchmark")=>{
            let state=RailState::load_isolated(&data_dir()?)?;
            let target=uia::target().ok_or("No unique official ChatGPT window; bring it to foreground")?;
            let samples=if args[1]=="--benchmark"{args.get(2).and_then(|s|s.parse::<u32>().ok()).unwrap_or(10).clamp(1,120)}else{1};
            println!("version={} pid={} saved_tabs={}",target.version,target.pid,state.tabs.len());
            let started=Instant::now();
            for i in 0..samples{
                let snap=uia::read(&target,&state.tabs)?;
                println!("sample={} time_ms={} rows={} status_rows={} current_resolved={} elapsed_ms={}",i+1,started.elapsed().as_millis(),snap.rows.len(),snap.marked_scans,snap.current.is_some(),snap.elapsed_ms);
                if snap.observations.len()!=snap.marked_scans{return Err("Unexpected duplicate observation".into());}
                if i+1<samples{thread::sleep(Duration::from_secs(5));}
            }
        }
        _=>println!("Rust alpha: --run | --probe | --benchmark [samples] | --preview [seconds] | --integrated-test [seconds] | --live-preview [seconds] | --overlay-test [seconds]. Production WPF is unchanged."),
    }
    Ok(())
}
#[cfg(not(windows))]
fn main() {
    eprintln!("Windows only");
}

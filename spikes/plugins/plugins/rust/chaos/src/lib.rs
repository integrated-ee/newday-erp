//! A deliberately misbehaving plugin. Each export exercises one sandbox limit or failure mode
//! so the .NET tests can prove the host turns it into a typed error and keeps running.

use core::hint::black_box;
use extism_pdk::*;

#[host_fn]
extern "ExtismHost" {
    fn report_progress(n: String);
}

/// Runaway loop that reports its counter to the host every 1,000 iterations. With a fuel
/// limit, the last reported value shows where the plugin was stopped.
#[plugin_fn]
pub fn spin(_: ()) -> FnResult<()> {
    let mut i: u64 = 0;
    loop {
        i = black_box(i + 1);
        if i % 1000 == 0 {
            unsafe { report_progress(i.to_string())? };
        }
    }
}

/// Runaway loop with no host calls: only a timeout or cancellation can stop it.
#[plugin_fn]
pub fn spin_silent(_: ()) -> FnResult<()> {
    let mut i: u64 = 0;
    loop {
        i = black_box(i.wrapping_add(1));
    }
}

/// Allocates the number of MiB given as input and touches every page.
#[plugin_fn]
pub fn grow(input: String) -> FnResult<String> {
    let mb: usize = input.trim().parse().unwrap_or(1);
    let v = black_box(vec![7u8; mb * 1024 * 1024]);
    let mut sum: u64 = 0;
    for chunk in v.chunks(4096) {
        sum += chunk[0] as u64;
    }
    Ok(sum.to_string())
}

/// Executes the WebAssembly `unreachable` instruction: a hard trap.
#[plugin_fn]
pub fn trap(_: ()) -> FnResult<()> {
    core::arch::wasm32::unreachable()
}

/// Returns an error through the PDK, the well-behaved way to fail.
#[plugin_fn]
pub fn fail(_: ()) -> FnResult<()> {
    Err(Error::msg("validator refused: missing config").into())
}

/// Fails with a message that imitates the runtime's own fuel error. The .NET SDK reports
/// plugin errors and runtime errors as the same exception with text only, so a host that
/// classifies by message can be misled.
#[plugin_fn]
pub fn spoof(_: ()) -> FnResult<()> {
    Err(Error::msg("plugin ran out of fuel").into())
}

static CALLS: core::sync::atomic::AtomicU64 = core::sync::atomic::AtomicU64::new(0);

/// Counts calls in a global. On a reused instance the count survives between calls, so a
/// plugin's answer can depend on earlier commands; on a fresh instance it is always 1.
#[plugin_fn]
pub fn counter(_: ()) -> FnResult<String> {
    let n = CALLS.fetch_add(1, core::sync::atomic::Ordering::Relaxed) + 1;
    Ok(n.to_string())
}

/// Returns output that is not JSON.
#[plugin_fn]
pub fn bad_output(_: ()) -> FnResult<String> {
    Ok("this is not json".to_string())
}

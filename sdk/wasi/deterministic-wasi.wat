;; Deterministic WASI preview1 shim for New Day ERP (#179, spec docs/specs/deterministic-wasi.md).
;; Merged into extism-js / TypeScript partner plugins via Binaryen `wasm-merge` so the final binary
;; has ZERO `wasi_snapshot_preview1` imports and runs in Extism with `WithWasi = false`.
;;
;; Guarantees:
;; - Clock (`clock_time_get`): returns exact command-supplied UTC nanoseconds from host function
;;   `extism:host/user.wasi_clock_time_ns` (never host wall-clock time).
;; - Randomness (`random_get`): deterministic SplitMix64 PRNG seeded lazily once per call from
;;   `extism:host/user.wasi_random_seed` (derived from CommandId — identical on replay).
;; - Environment & args: empty (0 entries).
;; - Filesystem & sockets: denied (`EBADF` = 8); stdout/stderr writes succeed and discard.
;; - Linear memory bounds checked in i64 before any write/loop (`EFAULT` = 21 on invalid pointer/length).
;; - Process exit (`proc_exit`): traps cleanly (`unreachable`), caught by WasmPluginHost as `plugin.trap`.
(module
  ;; Guest plugin's linear memory, linked via `wasm-merge <plugin.wasm> main <shim.wasm> wasi_snapshot_preview1`.
  (import "main" "memory" (memory 1))

  ;; Deterministic host functions registered by WasmPluginHost under `extism:host/user`.
  (import "extism:host/user" "wasi_clock_time_ns" (func $host_clock_ns (result i64)))
  (import "extism:host/user" "wasi_random_seed" (func $host_random_seed (result i64)))

  ;; Per-instance SplitMix64 PRNG state (fresh Wasm instance per call -> zero cross-call leakage).
  (global $rng_initialized (mut i32) (i32.const 0))
  (global $rng_state (mut i64) (i64.const 0))

  ;; Returns 1 if [ptr, ptr + byte_len) fits inside linear memory without 32-bit wrap-around; else 0.
  (func $in_bounds (param $ptr i32) (param $byte_len i64) (result i32)
    (local $mem_bytes i64)
    (local $end i64)
    (local.set $mem_bytes (i64.shl (i64.extend_i32_u (memory.size)) (i64.const 16)))
    (local.set $end (i64.add (i64.extend_i32_u (local.get $ptr)) (local.get $byte_len)))
    ;; Check no i64 overflow and end <= mem_bytes
    (i32.and
      (i64.ge_u (local.get $end) (i64.extend_i32_u (local.get $ptr)))
      (i64.le_u (local.get $end) (local.get $mem_bytes)))
  )

  ;; SplitMix64 next u64 step: deterministic across every CPU and replay.
  (func $next_u64 (result i64)
    (local $z i64)
    (if (i32.eqz (global.get $rng_initialized))
      (then
        (global.set $rng_state (call $host_random_seed))
        (global.set $rng_initialized (i32.const 1))
      )
    )
    (global.set $rng_state (i64.add (global.get $rng_state) (i64.const 0x9e3779b97f4a7c15)))
    (local.set $z (global.get $rng_state))
    (local.set $z (i64.mul (i64.xor (local.get $z) (i64.shr_u (local.get $z) (i64.const 30))) (i64.const 0xbf58476d1ce4e5b9)))
    (local.set $z (i64.mul (i64.xor (local.get $z) (i64.shr_u (local.get $z) (i64.const 27))) (i64.const 0x94d049bb133111eb)))
    (i64.xor (local.get $z) (i64.shr_u (local.get $z) (i64.const 31)))
  )

  ;; clock_time_get(id: i32, precision: i64, time_ptr: i32) -> errno: i32
  (func (export "clock_time_get") (param $id i32) (param $precision i64) (param $out_ptr i32) (result i32)
    (if (i32.eqz (call $in_bounds (local.get $out_ptr) (i64.const 8)))
      (then (return (i32.const 21))) ;; EFAULT
    )
    (i64.store (local.get $out_ptr) (call $host_clock_ns))
    (i32.const 0)
  )

  ;; clock_res_get(id: i32, res_ptr: i32) -> errno: i32 (1 ms resolution)
  (func (export "clock_res_get") (param $id i32) (param $out_ptr i32) (result i32)
    (if (i32.eqz (call $in_bounds (local.get $out_ptr) (i64.const 8)))
      (then (return (i32.const 21)))
    )
    (i64.store (local.get $out_ptr) (i64.const 1000000))
    (i32.const 0)
  )

  ;; random_get(buf: i32, buf_len: i32) -> errno: i32
  (func (export "random_get") (param $buf i32) (param $len i32) (result i32)
    (local $i i32)
    (local $word i64)
    (local $shift i64)
    (if (i32.eqz (call $in_bounds (local.get $buf) (i64.extend_i32_u (local.get $len))))
      (then (return (i32.const 21))) ;; EFAULT without corrupting memory
    )
    (local.set $i (i32.const 0))
    (block $done
      (loop $loop
        (br_if $done (i32.ge_u (local.get $i) (local.get $len)))
        (if (i32.eqz (i32.and (local.get $i) (i32.const 7)))
          (then
            (local.set $word (call $next_u64))
          )
        )
        (local.set $shift (i64.shl (i64.extend_i32_u (i32.and (local.get $i) (i32.const 7))) (i64.const 3)))
        (i32.store8
          (i32.add (local.get $buf) (local.get $i))
          (i32.wrap_i64 (i64.shr_u (local.get $word) (local.get $shift))))
        (local.set $i (i32.add (local.get $i) (i32.const 1)))
        (br $loop)
      )
    )
    (i32.const 0)
  )

  ;; environ_sizes_get(count_ptr: i32, buf_size_ptr: i32) -> errno: i32
  (func (export "environ_sizes_get") (param $count_ptr i32) (param $buf_size_ptr i32) (result i32)
    (if (i32.or
          (i32.eqz (call $in_bounds (local.get $count_ptr) (i64.const 4)))
          (i32.eqz (call $in_bounds (local.get $buf_size_ptr) (i64.const 4))))
      (then (return (i32.const 21)))
    )
    (i32.store (local.get $count_ptr) (i32.const 0))
    (i32.store (local.get $buf_size_ptr) (i32.const 0))
    (i32.const 0)
  )

  ;; environ_get(environ: i32, environ_buf: i32) -> errno: i32
  (func (export "environ_get") (param $environ i32) (param $buf i32) (result i32)
    (i32.const 0)
  )

  ;; args_sizes_get(argc_ptr: i32, argv_buf_size_ptr: i32) -> errno: i32
  (func (export "args_sizes_get") (param $argc_ptr i32) (param $buf_size_ptr i32) (result i32)
    (if (i32.or
          (i32.eqz (call $in_bounds (local.get $argc_ptr) (i64.const 4)))
          (i32.eqz (call $in_bounds (local.get $buf_size_ptr) (i64.const 4))))
      (then (return (i32.const 21)))
    )
    (i32.store (local.get $argc_ptr) (i32.const 0))
    (i32.store (local.get $buf_size_ptr) (i32.const 0))
    (i32.const 0)
  )

  ;; args_get(argv: i32, argv_buf: i32) -> errno: i32
  (func (export "args_get") (param $argv i32) (param $buf i32) (result i32)
    (i32.const 0)
  )

  ;; fd_fdstat_get(fd: i32, stat_ptr: i32) -> errno: i32
  ;; stdout(1) and stderr(2) report CHARACTER_DEVICE(2); all other fds return EBADF(8).
  (func (export "fd_fdstat_get") (param $fd i32) (param $stat_ptr i32) (result i32)
    (if (i32.or (i32.eq (local.get $fd) (i32.const 1)) (i32.eq (local.get $fd) (i32.const 2)))
      (then
        (if (i32.eqz (call $in_bounds (local.get $stat_ptr) (i64.const 24)))
          (then (return (i32.const 21)))
        )
        (i64.store (local.get $stat_ptr) (i64.const 0))
        (i64.store (i32.add (local.get $stat_ptr) (i32.const 8)) (i64.const 0))
        (i64.store (i32.add (local.get $stat_ptr) (i32.const 16)) (i64.const 0))
        (i32.store8 (local.get $stat_ptr) (i32.const 2))
        (return (i32.const 0))
      )
    )
    (i32.const 8)
  )

  ;; fd_write(fd: i32, iovs: i32, iovs_len: i32, nwritten_ptr: i32) -> errno: i32
  ;; Discards stdout(1)/stderr(2) cleanly returning total bytes; denies all other fds with EBADF(8).
  ;; Bounds-checks iovs array, each ciovec buffer range, and nwritten_ptr before accessing memory.
  (func (export "fd_write") (param $fd i32) (param $iovs i32) (param $iovs_len i32) (param $nwritten_ptr i32) (result i32)
    (local $i i32)
    (local $entry i32)
    (local $buf_ptr i32)
    (local $buf_len i32)
    (local $total i64)
    (if (i32.eqz (call $in_bounds (local.get $nwritten_ptr) (i64.const 4)))
      (then (return (i32.const 21)))
    )
    (if (i32.and (i32.ne (local.get $fd) (i32.const 1)) (i32.ne (local.get $fd) (i32.const 2)))
      (then
        (i32.store (local.get $nwritten_ptr) (i32.const 0))
        (return (i32.const 8))
      )
    )
    ;; Validate iovs[0..iovs_len) fits in linear memory (8 bytes per ciovec)
    (if (i32.eqz (call $in_bounds (local.get $iovs) (i64.mul (i64.extend_i32_u (local.get $iovs_len)) (i64.const 8))))
      (then (return (i32.const 21)))
    )
    (local.set $i (i32.const 0))
    (local.set $total (i64.const 0))
    (block $done
      (loop $loop
        (br_if $done (i32.ge_u (local.get $i) (local.get $iovs_len)))
        (local.set $entry (i32.add (local.get $iovs) (i32.mul (local.get $i) (i32.const 8))))
        (local.set $buf_ptr (i32.load (local.get $entry)))
        (local.set $buf_len (i32.load (i32.add (local.get $entry) (i32.const 4))))
        (if (i32.eqz (call $in_bounds (local.get $buf_ptr) (i64.extend_i32_u (local.get $buf_len))))
          (then (return (i32.const 21)))
        )
        (local.set $total (i64.add (local.get $total) (i64.extend_i32_u (local.get $buf_len))))
        (if (i64.gt_u (local.get $total) (i64.const 0xffffffff))
          (then (return (i32.const 61))) ;; EOVERFLOW
        )
        (local.set $i (i32.add (local.get $i) (i32.const 1)))
        (br $loop)
      )
    )
    (i32.store (local.get $nwritten_ptr) (i32.wrap_i64 (local.get $total)))
    (i32.const 0)
  )

  ;; fd_read: always denied (EBADF = 8)
  (func (export "fd_read") (param $fd i32) (param $iovs i32) (param $iovs_len i32) (param $nread_ptr i32) (result i32)
    (if (call $in_bounds (local.get $nread_ptr) (i64.const 4))
      (then (i32.store (local.get $nread_ptr) (i32.const 0)))
    )
    (i32.const 8)
  )

  ;; fd_close: ok for stdout/stderr, EBADF otherwise
  (func (export "fd_close") (param $fd i32) (result i32)
    (if (i32.or (i32.eq (local.get $fd) (i32.const 1)) (i32.eq (local.get $fd) (i32.const 2)))
      (then (return (i32.const 0)))
    )
    (i32.const 8)
  )

  ;; fd_seek: always denied (EBADF = 8)
  (func (export "fd_seek") (param $fd i32) (param $offset i64) (param $whence i32) (param $newoffset_ptr i32) (result i32)
    (i32.const 8)
  )

  ;; fd_prestat_get: EBADF (8) -> tells WASI-libc there are zero preopened directories (no filesystem)
  (func (export "fd_prestat_get") (param $fd i32) (param $buf_ptr i32) (result i32)
    (i32.const 8)
  )

  ;; fd_prestat_dir_name: EBADF (8)
  (func (export "fd_prestat_dir_name") (param $fd i32) (param $path_ptr i32) (param $path_len i32) (result i32)
    (i32.const 8)
  )

  ;; sched_yield: no-op success
  (func (export "sched_yield") (result i32)
    (i32.const 0)
  )

  ;; proc_exit: clean Wasm trap (caught as plugin.trap, never terminates host process)
  (func (export "proc_exit") (param $code i32)
    (unreachable)
  )
)

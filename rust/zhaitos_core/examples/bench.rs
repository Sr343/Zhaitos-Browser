//! Fase 12: pruebas de rendimiento del nucleo Rust (sin dependencias extra).
//! Uso:  cargo run --release --example bench
//!       cargo run --release --example bench -- ruta\a\lista1.txt ruta\a\lista2.txt   (listas reales)
//! Mide: tiempo de construccion, memoria reservada, latencia media/p99 por consulta y rendimiento total.
use std::alloc::{GlobalAlloc, Layout, System};
use std::collections::HashSet;
use std::sync::atomic::{AtomicIsize, Ordering};
use std::time::Instant;

use zhaitos_core::cosmetic::CosEngine;
use zhaitos_core::netfilter::{req, NetEngine};

/// Contador de memoria: suma lo reservado menos lo liberado.
struct Counting;
static LIVE: AtomicIsize = AtomicIsize::new(0);
unsafe impl GlobalAlloc for Counting {
    unsafe fn alloc(&self, l: Layout) -> *mut u8 { LIVE.fetch_add(l.size() as isize, Ordering::Relaxed); System.alloc(l) }
    unsafe fn dealloc(&self, p: *mut u8, l: Layout) { LIVE.fetch_sub(l.size() as isize, Ordering::Relaxed); System.dealloc(p, l) }
    unsafe fn realloc(&self, p: *mut u8, l: Layout, new: usize) -> *mut u8 {
        let r = System.realloc(p, l, new);
        if !r.is_null() { LIVE.fetch_add(new as isize - l.size() as isize, Ordering::Relaxed); }
        r
    }
}
#[global_allocator]
static A: Counting = Counting;

fn mb(b: isize) -> f64 { b as f64 / 1_048_576.0 }

/// Generador determinista (sin `rand`).
struct Lcg(u64);
impl Lcg { fn next(&mut self) -> u64 { self.0 = self.0.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407); self.0 >> 33 } }

fn synthetic_lists(n: usize) -> String {
    let mut r = Lcg(42);
    let mut s = String::new();
    for i in 0..n {
        match r.next() % 6 {
            0 => s.push_str(&format!("||ads{i}.example{}.com^\n", i % 97)),
            1 => s.push_str(&format!("/banner{i}/*$image,third-party\n")),
            2 => s.push_str(&format!("||track{i}.net^$script,domain=site{}.com|~safe.com\n", i % 50)),
            3 => s.push_str(&format!("@@||cdn{i}.example.org/ok^\n")),
            4 => s.push_str(&format!("example{}.com##.ad-slot-{i}\n", i % 300)),
            _ => s.push_str(&format!("##.promo-{i}\n")),
        }
    }
    s.push_str("/track[0-9]+pixel/\nsite1.com##+js(aopr, adsbygoogle)\n");
    s
}

fn urls(n: usize) -> Vec<(String, String, u16)> {
    let mut r = Lcg(7);
    (0..n).map(|_| {
        let k = r.next() as usize;
        let url = match k % 5 {
            0 => format!("https://ads{}.example{}.com/x.js", k % 50_000, k % 97),
            1 => format!("https://cdn.site.com/banner{}/a.png", k % 50_000),
            2 => format!("https://track{}.net/p?u={k}", k % 50_000),
            3 => format!("https://news.site{}.com/articulo/{k}", k % 50),
            _ => format!("https://img.cdn{}.org/foto{k}.jpg?w=300", k % 1000),
        };
        let page = format!("site{}.com", k % 50);
        let ty = [req::SCRIPT, req::IMAGE, req::XHR, req::SUBDOCUMENT][k % 4];
        (url, page, ty)
    }).collect()
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let text = if args.is_empty() {
        println!("Listas sinteticas: 60 000 reglas (usa rutas como argumentos para listas reales)");
        synthetic_lists(60_000)
    } else {
        args.iter().map(|p| std::fs::read_to_string(p).expect("no se pudo leer la lista")).collect::<Vec<_>>().join("\n")
    };
    // Reparto aproximado como en C#: lineas con ## / #@# / #?# son cosmeticas.
    let (cos, net): (Vec<&str>, Vec<&str>) = text.lines().map(str::trim)
        .filter(|l| !l.is_empty() && !l.starts_with('!') && !l.starts_with('['))
        .partition(|l| l.contains("##") || l.contains("#@#") || l.contains("#?#") || l.contains("#$#"));

    let before = LIVE.load(Ordering::Relaxed);
    let t = Instant::now();
    let engine = NetEngine::build(net.iter().copied(), &HashSet::new());
    let net_build = t.elapsed();
    let net_mem = LIVE.load(Ordering::Relaxed) - before;

    let before = LIVE.load(Ordering::Relaxed);
    let t = Instant::now();
    let cosm = CosEngine::build(cos.iter().copied());
    let cos_build = t.elapsed();
    let cos_mem = LIVE.load(Ordering::Relaxed) - before;

    println!("\n== Construccion ==");
    println!("Red:       {:>7} reglas · {:>8.1} ms · {:>6.1} MB ({} omitidas)", engine.net_count(), net_build.as_secs_f64() * 1e3, mb(net_mem), engine.skipped_count());
    println!("Cosmetico: {:>7} reglas · {:>8.1} ms · {:>6.1} MB", cosm.cosmetic_count + cosm.procedural_count + cosm.scriptlet_count, cos_build.as_secs_f64() * 1e3, mb(cos_mem));

    let qs = urls(200_000);
    let mut lat = Vec::with_capacity(qs.len());
    let mut blocked = 0usize;
    let t = Instant::now();
    for (u, p, ty) in &qs {
        let s = Instant::now();
        if engine.should_block(u, p, *ty).is_some() { blocked += 1; }
        lat.push(s.elapsed().as_nanos() as u64);
    }
    let total = t.elapsed();
    lat.sort_unstable();
    let avg = lat.iter().sum::<u64>() as f64 / lat.len() as f64;
    println!("\n== Consultas de red ({} peticiones) ==", qs.len());
    println!("Bloqueadas: {blocked} · media {:.2} µs · p50 {:.2} µs · p99 {:.2} µs · max {:.2} µs · {:.0} consultas/s",
        avg / 1e3, lat[lat.len() / 2] as f64 / 1e3, lat[lat.len() * 99 / 100] as f64 / 1e3, *lat.last().unwrap() as f64 / 1e3,
        qs.len() as f64 / total.as_secs_f64());

    let t = Instant::now();
    let mut sels = 0usize;
    for i in 0..20_000 { sels += cosm.host_selectors(&format!("www.example{}.com", i % 300), 0).len(); }
    println!("\n== Consultas cosmeticas (20 000 paginas) ==");
    println!("{:.2} µs por pagina · {sels} selectores devueltos", t.elapsed().as_secs_f64() * 1e6 / 20_000.0);
    println!("\nMemoria total viva del proceso: {:.1} MB", mb(LIVE.load(Ordering::Relaxed)));
}

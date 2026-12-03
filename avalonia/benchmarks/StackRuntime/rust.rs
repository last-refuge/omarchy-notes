use anyhow::{Result, ensure};
use notes_core::{document::Document, library::Query};
use notes_editor::{Editor, Position};
use notes_storage::Store;
use serde_json::{Value, json};
use std::{fs, hint::black_box, path::Path, time::Instant};

fn measure(mut operation: impl FnMut(usize) -> Result<()>, count: usize) -> Result<Value> {
    let mut values = Vec::with_capacity(count);
    for index in 0..count {
        let start = Instant::now();
        operation(index)?;
        values.push(start.elapsed().as_secs_f64() * 1000.);
    }
    Ok(json!({"sample_values_ms": values, "samples": count}))
}
fn memory() -> Value {
    let status = fs::read_to_string("/proc/self/status").unwrap_or_default();
    let read = |field: &str| {
        status
            .lines()
            .find(|s| s.starts_with(field))
            .and_then(|s| s.split_whitespace().nth(1))
            .and_then(|s| s.parse::<u64>().ok())
            .map(|s| s * 1024)
    };
    json!({"rss_bytes":read("VmRSS:"),"high_water_rss_bytes":read("VmHWM:")})
}
fn main() -> Result<()> {
    let arguments: Vec<_> = std::env::args().collect();
    ensure!(
        arguments.len() == 3,
        "Use probe FIXTURE_DIRECTORY NEW_TRIAL_DIRECTORY"
    );
    let fixtures = Path::new(&arguments[1]);
    let out = Path::new(&arguments[2]);
    ensure!(
        !out.join("result.json").exists(),
        "Refusing to overwrite a result"
    );
    let mut result = json!({"stack":"rust","pid":std::process::id(),"measurements":{},"memory":{},"checks":{},"warmup":{"parse_per_fixture":5,"serialize_per_fixture":5,"editor_edits_per_fixture":20,"query_calls":20,"conversion_per_fixture":5},"scope":"Production library operations. No GUI rendering, native input or process-start timer. SQLite is bundled locked rusqlite; file reads/fixtures/result writing excluded from individual operation timers."});
    result["memory"]["before"] = memory();
    result["sqlite_version"] = json!(rusqlite::version());
    let typical_text = fs::read_to_string(fixtures.join("typical.json"))?;
    for name in ["typical", "medium", "large"] {
        let text = fs::read_to_string(fixtures.join(format!("{name}.json")))?;
        let document = Document::from_json(&text)?;
        let count = if name == "typical" { 1000 } else { 30 };
        for _ in 0..5 {
            black_box(Document::from_json(&text)?);
            black_box(serde_json::to_string(&document)?);
        }
        result["measurements"][format!("{name}_parse_validate")] = measure(
            |_| {
                black_box(Document::from_json(&text)?);
                Ok(())
            },
            count,
        )?;
        result["measurements"][format!("{name}_serialize")] = measure(
            |_| {
                black_box(serde_json::to_string(&document)?);
                Ok(())
            },
            count,
        )?;
        result["measurements"][format!("{name}_model_construct")] = measure(
            |_| {
                black_box(Editor::new(document.clone()));
                Ok(())
            },
            if name == "typical" { 100 } else { 10 },
        )?;
        let leaves = document.leaves();
        let first = leaves.first().unwrap().id.clone();
        let last = leaves.last().unwrap().id.clone();
        let mut warm = Editor::new(document.clone());
        for i in 0..20 {
            let id = if i % 2 == 0 { &first } else { &last };
            let offset = warm.global(&Position {
                block: id.clone(),
                offset: 0,
            });
            warm.select(offset, false);
            warm.insert("z", 1000 + i * 1000)?;
        }
        drop(warm);
        let mut editor = Editor::new(document.clone());
        let edits = if name == "typical" { 1000 } else { 100 };
        result["measurements"][format!("{name}_select_leaf_and_insert")] = measure(
            |i| {
                let id = if i % 2 == 0 { &first } else { &last };
                let offset = editor.global(&Position {
                    block: id.clone(),
                    offset: 0,
                });
                editor.select(offset, false);
                editor.insert("z", 1000 + i as u64 * 1000)
            },
            edits,
        )?;
        ensure!(
            editor.revision == edits as u64,
            "Not every model edit committed"
        );
        let final_text = editor.text();
        let history = editor.history_usage();
        result["checks"][name] = json!({"paragraph_leaves":leaves.len(),"inserted_characters":edits,"revision":editor.revision,"retained_undo_steps":history.undo_steps,"history_bytes_implementation_accounting":history.allocated_bytes,"history_limit_reached":history.limit_reached});
        fs::write(out.join(format!("{name}-edited.txt")), &final_text)?;
        result["measurements"][format!("{name}_undo")] = measure(
            |_| {
                editor.undo();
                Ok(())
            },
            history.undo_steps,
        )?;
        result["measurements"][format!("{name}_redo")] = measure(
            |_| {
                editor.redo();
                Ok(())
            },
            history.undo_steps,
        )?;
        ensure!(
            editor.text() == final_text,
            "Redo did not restore exact edited text"
        );
        if name != "large" {
            for _ in 0..5 {
                black_box(notes_exchange::markdown::export(&document)?);
                black_box(notes_exchange::html::export(&document));
            }
            result["measurements"][format!("{name}_markdown_export")] = measure(
                |_| {
                    black_box(notes_exchange::markdown::export(&document)?);
                    Ok(())
                },
                if name == "typical" { 100 } else { 10 },
            )?;
            result["measurements"][format!("{name}_html_export")] = measure(
                |_| {
                    black_box(notes_exchange::html::export(&document));
                    Ok(())
                },
                if name == "typical" { 100 } else { 10 },
            )?;
            fs::write(
                out.join(format!("{name}.md")),
                notes_exchange::markdown::export(&document)?.text,
            )?;
            fs::write(
                out.join(format!("{name}.html")),
                notes_exchange::html::export(&document),
            )?;
        }
        result["memory"][name] = memory();
        fs::write(
            out.join("result.partial.json"),
            serde_json::to_vec_pretty(&result)?,
        )?;
    }
    let root = out.join("library");
    let start = Instant::now();
    let mut store = Store::open(&root)?;
    result["measurements"]["library_open_validate_10000"] =
        json!({"samples":1,"sample_values_ms":[start.elapsed().as_secs_f64()*1000.]});
    for i in 0..20 {
        black_box(store.query(&Query {
            text: if i % 2 == 0 {
                "research".into()
            } else {
                String::new()
            },
            ..Default::default()
        })?);
    }
    for (name, text) in [
        ("metadata_page_200", ""),
        ("fts_prefix_200", "research"),
        ("fts_two_terms_200", "road budget"),
    ] {
        result["measurements"][name] = measure(
            |_| {
                let page = store.query(&Query {
                    text: text.into(),
                    ..Default::default()
                })?;
                ensure!(
                    page.rows.len() == 200 && page.has_more,
                    "Expected full metadata page"
                );
                black_box(page);
                Ok(())
            },
            100,
        )?;
    }
    let mut ids = vec![];
    result["measurements"]["read_all_10000_documents"] = measure(
        |_| {
            let library = store.load()?;
            ensure!(library.notes.len() == 10000, "Wrong library cardinality");
            ids = library.notes.iter().map(|n| n.id.clone()).collect();
            black_box(library);
            Ok(())
        },
        1,
    )?;
    let body = Document::from_json(&typical_text)?;
    let mut created = vec![];
    result["measurements"]["durable_create_typical"] = measure(
        |_| {
            created.push(store.create(body.clone(), None)?);
            Ok(())
        },
        50,
    )?;
    let mut note = created.remove(0);
    result["measurements"]["durable_save_typical"] = measure(
        |i| {
            note.body.blocks[0].spans[0] =
                notes_core::document::Span::text(format!("Saved revision {}", i + 1));
            let receipt = store.save(&note).map_err(|e| anyhow::anyhow!("{e:?}"))?;
            note.revision = receipt.revision;
            Ok(())
        },
        50,
    )?;
    ensure!(note.revision == 51, "Durable save revision mismatch");
    result["checks"]["library"] = json!({"seed_notes":10000,"created_notes":50,"last_saved_revision":note.revision,"first_note_id":ids.first(),"sql_query_samples_per_kind":100,"create_save_synchronous":"FULL","journal_mode":"WAL"});
    fs::write(
        out.join("result.partial.json"),
        serde_json::to_vec_pretty(&result)?,
    )?;
    let mut pdf_pages = vec![];
    result["measurements"]["pdf_typical_a4_publish"] = measure(
        |i| {
            let report = notes_export::export(
                &root,
                &body,
                &out.join(format!("typical-{i}.pdf")),
                notes_export::Paper::A4,
                &Default::default(),
            )?;
            pdf_pages.push(report.pages);
            Ok(())
        },
        5,
    )?;
    result["checks"]["pdf_pages"] = json!(pdf_pages);
    let attachment_path = fixtures.join("attachment-32m.bin");
    ensure!(
        fs::metadata(&attachment_path)?.len() == 32 * 1024 * 1024,
        "Prepare the exact shared32MiB input"
    );
    let mut attachment_ids = vec![];
    for (index, label) in ["attachment_import_32m", "attachment_duplicate_content_32m"]
        .into_iter()
        .enumerate()
    {
        let mut fragment = None;
        result["measurements"][label] = measure(
            |_| {
                fragment = Some(store.import_media(
                    &note.id,
                    notes_storage::media::Import::Files {
                        paths: vec![attachment_path.clone()],
                        images: Some(false),
                    },
                )?);
                Ok(())
            },
            1,
        )?;
        let fragment = fragment.unwrap();
        let id = fragment
            .references("attachment")
            .into_iter()
            .next()
            .unwrap();
        let info = notes_storage::media::attachment_info(&root, &id)?;
        ensure!(
            info.size == 32 * 1024 * 1024,
            "Wrong imported attachment bytes"
        );
        attachment_ids.push(id);
        note.body.blocks.extend(fragment.blocks);
        result["measurements"][format!("attachment_insert_save_{}", index + 1)] = measure(
            |_| {
                let receipt = store.save(&note).map_err(|e| anyhow::anyhow!("{e:?}"))?;
                note.revision = receipt.revision;
                Ok(())
            },
            1,
        )?;
    }
    ensure!(
        attachment_ids[0] != attachment_ids[1],
        "Duplicate content must get fresh attachment identities"
    );
    let first_info = notes_storage::media::attachment_info(&root, &attachment_ids[0])?;
    let second_info = notes_storage::media::attachment_info(&root, &attachment_ids[1])?;
    ensure!(
        first_info.hash == second_info.hash,
        "Duplicate content did not deduplicate"
    );
    result["checks"]["media"] = json!({"input_bytes":32*1024*1024,"attachment_ids":attachment_ids,"blob_hash":first_info.hash,"note_revision":note.revision});
    result["memory"]["before_close"] = memory();
    let start = Instant::now();
    drop(store);
    result["measurements"]["library_close"] =
        json!({"samples":1,"sample_values_ms":[start.elapsed().as_secs_f64()*1000.]});
    let start = Instant::now();
    let reopened = Store::open(&root)?;
    result["measurements"]["library_reopen_validate_10050"] =
        json!({"samples":1,"sample_values_ms":[start.elapsed().as_secs_f64()*1000.]});
    ensure!(
        reopened.query(&Query::default())?.rows.len() == 200,
        "Reopened store unusable"
    );
    drop(reopened);
    let backup = out.join("backup");
    let mut manifest = None;
    result["measurements"]["closed_library_backup_10050_plus_32m"] = measure(
        |_| {
            manifest = Some(notes_storage::backup::create(&root, &backup)?.manifest);
            Ok(())
        },
        1,
    )?;
    let manifest = manifest.unwrap();
    ensure!(
        manifest.notes == 10050 && manifest.blobs == 1,
        "Backup cardinality mismatch"
    );
    result["checks"]["backup"] =
        json!({"notes":manifest.notes,"blobs":manifest.blobs,"bytes":manifest.bytes});
    result["measurements"]["inspect_backup_10050_plus_32m"] = measure(
        |_| {
            let verified = notes_storage::backup::inspect(&backup)?;
            ensure!(verified.manifest.blobs == 1, "Inspect lost blob");
            Ok(())
        },
        1,
    )?;
    result["measurements"]["restore_backup_10050_plus_32m"] = measure(
        |_| {
            let verified = notes_storage::backup::restore_to_new(&backup, &out.join("restored"))?;
            ensure!(verified.manifest.notes == 10050, "Restore lost notes");
            Ok(())
        },
        1,
    )?;
    result["memory"]["final"] = memory();
    fs::write(out.join("result.json"), serde_json::to_vec_pretty(&result)?)?;
    println!("Completed Rust paired-library probe");
    Ok(())
}

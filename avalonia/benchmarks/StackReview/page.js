(() => {
  'use strict';

  const byId = id => document.getElementById(id);
  const setText = (id, value) => {
    const element = byId(id);
    if (element) element.textContent = value;
  };
  const finite = value => typeof value === 'number' && Number.isFinite(value);
  const number = (value, digits = 2) => new Intl.NumberFormat('en-US', {
    maximumFractionDigits: digits,
    minimumFractionDigits: digits,
  }).format(value);
  const seconds = value => `${number(value, value < 1 ? 3 : 2)} s`;
  const milliseconds = value => finite(value) ? `${number(value, 1)} ms` : 'Not recorded';
  const duration = value => {
    const absolute = Math.abs(value);
    if (absolute < 60) return `${number(absolute, absolute < 1 ? 1 : 0)} seconds`;
    if (absolute < 3600) return `${number(absolute / 60, 1)} minutes`;
    return `${number(absolute / 3600, 1)} hours`;
  };
  const setBar = (id, value, maximum) => {
    const element = byId(id);
    if (element) element.style.setProperty('--bar', `${maximum > 0 ? 100 * value / maximum : 0}%`);
  };

  // The head restores a stored choice before paint. Without a choice, follow the OS.
  const themeToggle = byId('theme-toggle');
  const preference = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
  let chosenTheme = null;
  try {
    const stored = localStorage.getItem('notes-report-theme');
    if (stored === 'light' || stored === 'dark') chosenTheme = stored;
  } catch (_) { /* A blocked storage area must not disable the theme switch. */ }
  const applyTheme = theme => {
    document.documentElement.dataset.theme = theme;
    if (themeToggle) {
      themeToggle.setAttribute('aria-label', 'Dark theme');
      themeToggle.setAttribute('aria-pressed', String(theme === 'dark'));
    }
    setText('theme-label', theme === 'dark' ? 'Dark' : 'Light');
  };
  applyTheme(chosenTheme || (preference && preference.matches ? 'dark' : 'light'));
  if (themeToggle) themeToggle.addEventListener('click', () => {
    chosenTheme = document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark';
    applyTheme(chosenTheme);
    try { localStorage.setItem('notes-report-theme', chosenTheme); } catch (_) { /* Optional persistence. */ }
  });
  const followSystemTheme = event => {
    if (!chosenTheme) applyTheme(event.matches ? 'dark' : 'light');
  };
  if (preference && preference.addEventListener) preference.addEventListener('change', followSystemTheme);
  else if (preference && preference.addListener) preference.addListener(followSystemTheme);

  let data = null;
  const dataElement = byId('review-data');
  if (dataElement) {
    try { data = JSON.parse(dataElement.textContent); } catch (_) { /* Keep the static report readable. */ }
  }

  const buildMetric = byId('build-metric');
  const buildModes = [...document.querySelectorAll('[data-build-mode]')];
  let buildMode = 'release';
  const metricSuffixes = { clean: 'clean_build', ui: 'ui_edit', core: 'core_edit', app: 'app_edit', noop: 'noop' };
  const metricNames = {
    clean: 'Clean build', ui: 'UI edit', core: 'Core edit', app: 'CLI shim edit',
    noop: 'No-change build', test: 'Focused edit-and-test loop', error: 'Compiler error feedback',
  };
  function updateBuild() {
    if (!data || !data.build || !buildMetric) return;
    const metric = buildMetric.value in metricNames ? buildMetric.value : 'ui';
    const isFeedback = metric === 'test' || metric === 'error';
    const baseMode = buildMode === 'release' ? 'release' : 'debug';
    const basePhase = metric === 'test' ? 'core_edit_test_loop' : metric === 'error' ? 'compiler_error_feedback' : `${baseMode}_${metricSuffixes[metric]}`;
    const warmPhase = buildMode === 'warm' && !isFeedback && metric !== 'clean' ? `roslyn_server_${metricSuffixes[metric]}` : basePhase;
    const rust = data.build[basePhase] && data.build[basePhase].rust && data.build[basePhase].rust.wall_seconds;
    const csharp = data.build[warmPhase] && data.build[warmPhase].csharp && data.build[warmPhase].csharp.wall_seconds;
    if (!rust || !csharp || !finite(rust.median) || !finite(csharp.median)) return;
    const maximum = Math.max(rust.median, csharp.median);
    setBar('build-rust-bar', rust.median, maximum);
    setBar('build-csharp-bar', csharp.median, maximum);
    setText('build-rust-value', seconds(rust.median));
    setText('build-csharp-value', seconds(csharp.median));
    setText('build-rust-samples', `n = ${rust.n}`);
    setText('build-csharp-samples', `n = ${csharp.n}`);
    setText('build-scale', `Shared scale · 0–${seconds(maximum)} · lower is shorter`);
    let context;
    if (isFeedback) {
      context = metric === 'test'
        ? 'Focused Debug edit-and-test loop. Both compiler servers were off; this measurement is the same in every mode.'
        : 'Debug build with an intentional error in the thin CLI shim: command start to failure return. Both compiler servers were off. This does not rate diagnostic quality.';
    } else if (buildMode === 'warm' && metric === 'clean') {
      context = 'Clean Debug builds, with compiler servers off. No warm-server clean-build measurement was recorded.';
    } else if (buildMode === 'warm') {
      context = 'Debug builds: Rust baseline beside C# with its Roslyn compiler server already warm. Dependency files and the filesystem cache were warm.';
    } else {
      context = `${baseMode === 'release' ? 'Release' : 'Debug'} builds, with compiler servers off. Dependency files and the filesystem cache were warm.`;
    }
    if (metric === 'clean') context += ' Clean means an empty build-output directory, with dependencies already available.';
    setText('build-context', context);
    const faster = rust.median < csharp.median ? 'Rust' : 'C#';
    const ratio = maximum / Math.min(rust.median, csharp.median);
    setText('build-result', Math.abs(rust.median - csharp.median) < 0.00001
      ? 'The recorded medians are equal.'
      : `${faster === 'Rust' ? 'C#' : 'Rust'} took ${number(ratio, 1)}× as long as ${faster} for this ${metricNames[metric].toLowerCase()}.`);
    const chart = byId('build-chart');
    if (chart) chart.setAttribute('aria-label', `${metricNames[metric]}. Rust ${seconds(rust.median)}, C# ${seconds(csharp.median)}. Lower is shorter.`);
    buildModes.forEach(button => button.setAttribute('aria-pressed', String(button.dataset.buildMode === buildMode)));
  }
  buildModes.forEach(button => button.addEventListener('click', () => {
    if (['release', 'debug', 'warm'].includes(button.dataset.buildMode)) {
      buildMode = button.dataset.buildMode;
      updateBuild();
    }
  }));
  if (buildMetric) buildMetric.addEventListener('change', updateBuild);
  updateBuild();

  const profileSelect = byId('profile');
  const workInputs = ['clean', 'app', 'core', 'noop'].map(byId).filter(Boolean);
  const blockingInput = byId('blocking');
  function countValue(input, ceiling = 10000) {
    if (!input) return 0;
    const parsed = Number(input.value);
    return Number.isFinite(parsed) ? Math.min(ceiling, Math.max(0, parsed)) : 0;
  }
  function updateWorkday() {
    if (!data || !data.analysis || !profileSelect) return;
    const profiles = data.analysis.calculator_profiles;
    const profile = profiles && (profiles[profileSelect.value] || profiles['debug-ui-roslyn-server']);
    if (!profile) return;
    const blocking = blockingInput ? countValue(blockingInput, 100) / 100 : 1;
    let rust = 0;
    let csharp = 0;
    let nonCleanDifference = 0;
    for (const key of ['clean', 'app', 'core', 'noop']) {
      const amount = countValue(byId(key));
      rust += amount * profile[key].rust;
      csharp += amount * profile[key].csharp;
      if (key !== 'clean') nonCleanDifference += amount * (profile[key].rust - profile[key].csharp);
    }
    const rawRust = rust;
    const rawCsharp = csharp;
    rust *= blocking;
    csharp *= blocking;
    const saved = rust - csharp;
    const winner = saved >= 0 ? 'C#' : 'Rust';
    const saving = byId('saving');
    if (saving) {
      saving.dataset.savedSeconds = String(saved);
      saving.dataset.rustSeconds = String(rawRust);
      saving.dataset.blockedRustSeconds = String(rust);
      saving.dataset.csharpSeconds = String(rawCsharp);
      saving.dataset.blockedCsharpSeconds = String(csharp);
      const numeral = saving.querySelector('.saving-number');
      const unit = saving.querySelector('.saving-unit');
      const formatted = duration(saved);
      const space = formatted.indexOf(' ');
      if (numeral && unit) {
        numeral.textContent = Math.abs(saved) < 0.05 ? '0' : formatted.slice(0, space);
        unit.textContent = Math.abs(saved) < 0.05 ? 'seconds difference' : `${formatted.slice(space + 1)} less waiting with ${winner}`;
      } else saving.textContent = Math.abs(saved) < 0.05 ? '0 seconds difference' : `${formatted} less waiting with ${winner}`;
    }
    setText('blocking-value', `${number(blocking * 100, 0)}%`);
    setText('edit-label', profileSelect.value.includes('cli') ? 'CLI shim edits' : 'UI edits');
    setText('rust-total', duration(rust));
    setText('csharp-total', duration(csharp));
    setText('saving-detail', blocking === 0
      ? 'At 0% blocking, none of the build time is counted as waiting. Build commands still take time to run.'
      : `Estimated blocked time per day, using ${number(blocking * 100, 0)}% of the measured build medians. The rest is assumed to overlap other work.`);
    setText('month-saving', Math.abs(saved) < 0.05 ? 'No difference at this setting' : `${duration(saved * 20)} with ${winner} over 20 workdays`);
    const cleanAdvantage = profile.clean.rust - profile.clean.csharp;
    setText('break-even', blocking === 0
      ? 'No blocked time at 0%'
      : Math.abs(nonCleanDifference) < 0.00001
        ? 'This edit mix is even before clean builds'
      : nonCleanDifference > 0
        ? 'C# is ahead before any clean builds'
        : cleanAdvantage > 0
          ? `${number(-nonCleanDifference / cleanAdvantage, 2)} clean builds/day puts C# level`
          : 'Clean builds do not offset this mix');
    setBar('day-rust-bar', rust, Math.max(rust, csharp));
    setBar('day-csharp-bar', csharp, Math.max(rust, csharp));
  }
  if (profileSelect) profileSelect.addEventListener('change', updateWorkday);
  workInputs.forEach(input => {
    input.addEventListener('input', updateWorkday);
    input.addEventListener('change', () => {
      input.value = String(countValue(input));
      updateWorkday();
    });
  });
  if (blockingInput) blockingInput.addEventListener('input', updateWorkday);
  updateWorkday();

  const nativeScenario = byId('native-scenario');
  function updateNative() {
    if (!data || !data.native || !nativeScenario) return;
    const scenario = data.native[Number(nativeScenario.value)];
    if (!scenario || !scenario.stacks) return;
    const phases = { launch: 'launch_summary_ms', switch: 'switch_summary_ms', close: 'server_key_close_summary_ms' };
    for (const [label, key] of Object.entries(phases)) {
      for (const stack of ['rust', 'csharp']) {
        const summary = scenario.stacks[stack] && scenario.stacks[stack][key];
        setText(`native-${label}-${stack}`, milliseconds(summary && summary.median));
      }
    }
    const r = scenario.stacks.rust;
    const c = scenario.stacks.csharp;
    const closeCount = r.server_key_close_summary_ms && c.server_key_close_summary_ms;
    setText('native-sample-note', `Median of ${r.launch_summary_ms.n} Rust / ${c.launch_summary_ms.n} C# launches; ${r.switch_summary_ms.n} note switches per stack.${closeCount ? ` Close: ${r.server_key_close_summary_ms.n} observations per stack.` : ' Passive key-notification close timing was not recorded for this fixture.'}`);
    const tailNote = byId('native-tail-note');
    if (tailNote) tailNote.hidden = nativeScenario.value !== '0';
  }
  if (nativeScenario) nativeScenario.addEventListener('change', updateNative);
  updateNative();

  const operationSearch = byId('op-search');
  const operationGroup = byId('op-group');
  const operationRows = [...document.querySelectorAll('tr.op-row')];
  const showOperations = byId('show-operations');
  let expandedOperations = false;
  function updateOperations() {
    if (!operationRows.length) return;
    const query = operationSearch ? operationSearch.value.trim().toLocaleLowerCase() : '';
    const group = operationGroup ? operationGroup.value : 'all';
    const filtered = Boolean(query || group !== 'all');
    const matches = operationRows.filter(row => (!query || (row.dataset.name || row.textContent).toLocaleLowerCase().includes(query)) && (group === 'all' || row.dataset.group === group));
    const visible = new Set(filtered || expandedOperations ? matches : matches.slice(0, 10));
    operationRows.forEach(row => { row.hidden = !visible.has(row); });
    setText('op-count', filtered ? `${matches.length} of ${operationRows.length} operations` : `Showing ${visible.size} of ${operationRows.length} operations`);
    const empty = byId('op-empty');
    if (empty) empty.hidden = matches.length !== 0;
    const wrapper = byId('op-table-wrap');
    if (wrapper) wrapper.hidden = matches.length === 0;
    if (showOperations) {
      showOperations.hidden = filtered || matches.length <= 10;
      showOperations.setAttribute('aria-expanded', String(expandedOperations));
      showOperations.textContent = expandedOperations ? 'Show fewer operations' : `Show all ${operationRows.length} operations`;
    }
  }
  if (operationSearch) operationSearch.addEventListener('input', updateOperations);
  if (operationGroup) operationGroup.addEventListener('change', updateOperations);
  if (showOperations) showOperations.addEventListener('click', () => {
    expandedOperations = !expandedOperations;
    updateOperations();
  });
  const clearSearch = byId('clear-search');
  if (clearSearch) clearSearch.addEventListener('click', () => {
    if (operationSearch) operationSearch.value = '';
    if (operationGroup) operationGroup.value = 'all';
    expandedOperations = false;
    updateOperations();
    if (operationSearch) operationSearch.focus();
  });
  updateOperations();
  window.addEventListener('beforeprint', () => {
    operationRows.forEach(row => { row.hidden = false; });
    const wrapper = byId('op-table-wrap');
    const empty = byId('op-empty');
    if (wrapper) wrapper.hidden = false;
    if (empty) empty.hidden = true;
    setText('op-count', `${operationRows.length} operations`);
    if (showOperations) showOperations.hidden = true;
  });
  window.addEventListener('afterprint', updateOperations);

  const mobileContents = byId('mobile-contents');
  const tocLinks = [...document.querySelectorAll('.toc-link')];
  const sectionIds = ['verdict', 'builds', 'workday', 'native', 'memory', 'internals', 'shipping', 'agent', 'method'];
  const sections = sectionIds.map(byId).filter(Boolean);
  const progress = byId('reading-progress');
  let scrollQueued = false;
  function updateReadingPosition() {
    scrollQueued = false;
    const top = window.scrollY || document.documentElement.scrollTop;
    const length = document.documentElement.scrollHeight - window.innerHeight;
    if (progress) progress.style.width = `${length > 0 ? Math.min(100, Math.max(0, top / length * 100)) : 100}%`;
    let current = sections.length ? sections[0].id : '';
    const readingLine = Math.min(180, window.innerHeight * 0.26);
    for (const section of sections) {
      if (section.getBoundingClientRect().top <= readingLine) current = section.id;
    }
    if (length > 0 && top >= length - 4 && sections.length) current = sections[sections.length - 1].id;
    tocLinks.forEach(link => {
      if (link.hash === `#${current}`) link.setAttribute('aria-current', 'location');
      else link.removeAttribute('aria-current');
    });
    const activeLink = tocLinks.find(link => link.hash === `#${current}`);
    const contentsSummary = byId('contents-summary');
    if (activeLink && contentsSummary) contentsSummary.setAttribute('aria-label', `Contents: ${activeLink.textContent.trim()}`);
  }
  const queueReadingPosition = () => {
    if (!scrollQueued) {
      scrollQueued = true;
      requestAnimationFrame(updateReadingPosition);
    }
  };
  window.addEventListener('scroll', queueReadingPosition, { passive: true });
  window.addEventListener('resize', queueReadingPosition, { passive: true });
  window.addEventListener('load', queueReadingPosition, { once: true });
  tocLinks.forEach(link => link.addEventListener('click', () => {
    if (mobileContents) mobileContents.open = false;
  }));
  document.addEventListener('click', event => {
    if (mobileContents && mobileContents.open && !mobileContents.contains(event.target)) mobileContents.open = false;
  });
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && mobileContents && mobileContents.open) {
      mobileContents.open = false;
      const summary = mobileContents.querySelector('summary');
      if (summary) summary.focus();
      return;
    }
    const target = event.target;
    const editing = target instanceof Element && (target.closest('input, textarea, select') || target.isContentEditable);
    if (event.key === '/' && !event.altKey && !event.ctrlKey && !event.metaKey && !editing && operationSearch) {
      event.preventDefault();
      operationSearch.focus();
    }
  });
  updateReadingPosition();
})();

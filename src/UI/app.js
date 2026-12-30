(function () {
  "use strict";

  var state = {
    profiles: [],
    currentDoc: null,
    pendingEdits: {},
    viewMode: "smart",
    processes: [],
    selectedPid: 0,
    activeCheats: [],
    lastHotkeyText: ""
  };

  function api(path, payload) {
    var opts = {
      method: payload ? "POST" : "GET",
      headers: { "Content-Type": "application/json" }
    };
    if (payload) opts.body = JSON.stringify(payload);
    return fetch(path, opts).then(function (r) { return r.json(); });
  }

  function toast(msg, isError) {
    var box = document.getElementById("toastContainer");
    var el = document.createElement("div");
    el.className = "toast" + (isError ? " error" : "");
    el.textContent = msg;
    box.appendChild(el);
    setTimeout(function () {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 3600);
  }

  function switchTab(tabId) {
    var btns = document.querySelectorAll(".nav-btn");
    for (var i = 0; i < btns.length; i++) {
      btns[i].classList.toggle("active", btns[i].getAttribute("data-tab") === tabId);
    }
    var panels = document.querySelectorAll(".tab-panel");
    for (var j = 0; j < panels.length; j++) {
      panels[j].classList.toggle("active", panels[j].id === "tab-" + tabId);
    }
    if (tabId === "trainer") refreshProcesses();
    if (tabId === "timemachine") refreshVault();
  }

  // Bind navigation tabs
  var navBtns = document.querySelectorAll(".nav-btn");
  for (var n = 0; n < navBtns.length; n++) {
    navBtns[n].addEventListener("click", function () {
      switchTab(this.getAttribute("data-tab"));
    });
  }

  // =========================================================================
  // HUB & PROFILES
  // =========================================================================
  function loadStatusAndProfiles() {
    api("/api/status").then(function (res) {
      if (!res.ok) return;
      state.profiles = res.profiles || [];
      state.activeCheats = res.activeCheats || [];
      renderProfiles();
      renderActiveCheats();
      updateBadges(res.snapshotCount || 0);
      if (res.watchedPath) {
        document.getElementById("inputWatchPath").value = res.watchedPath;
      }
      if (res.lastHotkeyEvent && res.lastHotkeyEvent !== state.lastHotkeyText) {
        state.lastHotkeyText = res.lastHotkeyEvent;
        document.getElementById("hotkeyTicker").textContent = res.lastHotkeyEvent;
      }
    });
  }

  function updateBadges(snapCount) {
    var dirtyCount = Object.keys(state.pendingEdits).length;
    var bDirty = document.getElementById("badgeDirty");
    bDirty.classList.toggle("hidden", dirtyCount === 0);
    bDirty.textContent = dirtyCount + " EDITED";

    var bCheats = document.getElementById("badgeCheats");
    bCheats.classList.toggle("hidden", state.activeCheats.length === 0);
    bCheats.textContent = state.activeCheats.length;

    document.getElementById("badgeSnaps").textContent = snapCount;
  }

  function renderProfiles() {
    var grid = document.getElementById("profilesGrid");
    grid.innerHTML = "";
    state.profiles.forEach(function (p) {
      var card = document.createElement("div");
      card.className = "profile-card";
      card.style.borderTopColor = p.accentColor || "#00F0FF";

      var hasSaveDir = p.savePaths && p.savePaths.length > 0;
      var hasTrainer = p.trainerPresets && p.trainerPresets.length > 0;

      card.innerHTML =
        '<div class="profile-top">' +
          '<div>' +
            '<div class="profile-title">' + esc(p.title) + '</div>' +
            '<div class="profile-dev">' + esc(p.developer) + ' &bull; ' + esc(p.engine) + '</div>' +
          '</div>' +
          '<span class="chip chip-cyan">' + esc(p.modeBadge) + '</span>' +
        '</div>' +
        '<div class="profile-notes">' + esc(p.notes) + '</div>' +
        '<div class="profile-actions"></div>';

      var act = card.querySelector(".profile-actions");
      if (p.saveFormat !== "live-only") {
        var btnBrowse = document.createElement("button");
        btnBrowse.className = "btn btn-sm btn-primary";
        btnBrowse.textContent = "Open Save Editor";
        btnBrowse.onclick = function () {
          if (p.es3Password) document.getElementById("inputEs3Pass").value = p.es3Password;
          switchTab("editor");
          browseNativeSaveFile(hasSaveDir ? p.savePaths[0] : "", p.id);
        };
        act.appendChild(btnBrowse);
      }

      if (hasTrainer) {
        var btnTr = document.createElement("button");
        btnTr.className = "btn btn-sm btn-ghost";
        btnTr.textContent = "Load Live Trainer (" + p.trainerPresets.length + ")";
        btnTr.onclick = function () {
          switchTab("trainer");
          showProfileTrainerPresets(p);
        };
        act.appendChild(btnTr);
      }

      if (hasSaveDir) {
        var btnTm = document.createElement("button");
        btnTm.className = "btn btn-sm btn-ghost";
        btnTm.textContent = "Arm Time-Machine";
        btnTm.onclick = function () {
          document.getElementById("inputWatchPath").value = p.savePaths[0];
          switchTab("timemachine");
          toast("Time-Machine target pre-filled for " + p.title);
        };
        act.appendChild(btnTm);
      }

      grid.appendChild(card);
    });
  }

  function refreshDiscoveredSaves() {
    api("/api/discover").then(function (res) {
      if (!res.ok) return;
      var box = document.getElementById("discoveredList");
      box.innerHTML = "";
      var saves = res.saves || [];
      if (saves.length === 0) {
        box.innerHTML = '<div class="glass-card">No local game saves detected yet. Drop any save file into Universal Save Studio!</div>';
        return;
      }
      saves.forEach(function (s) {
        var row = document.createElement("div");
        row.className = "save-hit-card";
        row.innerHTML =
          '<div>' +
            '<div class="save-hit-title">' + esc(s.gameTitle) + '</div>' +
            '<div class="save-hit-meta">' + esc(s.fileName) + ' &bull; ' + formatBytes(s.sizeBytes) + '</div>' +
            '<div class="save-hit-meta">' + esc(s.engine) + '</div>' +
          '</div>' +
          '<button class="btn btn-sm btn-accent">Edit Save</button>';
        row.querySelector("button").onclick = function () {
          openSaveByPath(s.filePath, s.profileId || "");
        };
        box.appendChild(row);
      });
    });
  }

  // =========================================================================
  // UNIVERSAL SAVE EDITOR STUDIO
  // =========================================================================
  function browseNativeSaveFile(initialDir, profileId) {
    api("/api/save/browse", { initialDir: initialDir || "" }).then(function (res) {
      if (res.ok && res.filePath) {
        openSaveByPath(res.filePath, profileId || "");
      }
    });
  }

  function openSaveByPath(filePath, profileId) {
    var pass = document.getElementById("inputEs3Pass").value.trim();
    api("/api/save/open", { filePath: filePath, password: pass, profileId: profileId || "" }).then(function (res) {
      if (!res.ok) {
        toast("Failed to parse save: " + res.error, true);
        return;
      }
      loadDocumentIntoStudio(res.document);
      switchTab("editor");
      toast("Loaded " + res.document.fileName + " (" + res.document.formatBadge + ")");
    });
  }

  function handleDroppedFile(file) {
    var reader = new FileReader();
    reader.onload = function () {
      var b64 = reader.result.split(",")[1];
      var pass = document.getElementById("inputEs3Pass").value.trim();
      api("/api/save/open", { fileName: file.name, base64Data: b64, password: pass }).then(function (res) {
        if (!res.ok) {
          toast("Open failed: " + res.error, true);
          return;
        }
        loadDocumentIntoStudio(res.document);
        toast("Opened dropped save: " + file.name);
      });
    };
    reader.readAsDataURL(file);
  }

  function loadDocumentIntoStudio(doc) {
    state.currentDoc = doc;
    state.pendingEdits = {};
    document.getElementById("emptyEditorState").classList.add("hidden");
    document.getElementById("docHeader").classList.remove("hidden");

    document.getElementById("docFileName").textContent = doc.fileName;
    document.getElementById("docFormatBadge").textContent = doc.formatBadge;
    document.getElementById("docFilePath").textContent = doc.filePath + " (" + formatBytes(doc.fileSizeBytes) + ")";

    var cryptoBadge = document.getElementById("docCryptoBadge");
    if (doc.wasEncrypted) {
      cryptoBadge.classList.remove("hidden");
      cryptoBadge.textContent = "AES-128 Auto-Decrypted";
    } else if (doc.wasCompressed) {
      cryptoBadge.classList.remove("hidden");
      cryptoBadge.textContent = "Compressed Stream";
    } else {
      cryptoBadge.classList.add("hidden");
    }

    renderDocumentFields();
    updateBadges(parseInt(document.getElementById("badgeSnaps").textContent, 10) || 0);
  }

  function recordFieldEdit(fieldId, newVal) {
    state.pendingEdits[fieldId] = String(newVal);
    var dirtyCount = Object.keys(state.pendingEdits).length;
    var bDirty = document.getElementById("badgeDirty");
    bDirty.classList.toggle("hidden", dirtyCount === 0);
    bDirty.textContent = dirtyCount + " EDITED";
  }

  function renderDocumentFields() {
    if (!state.currentDoc) return;
    var filter = document.getElementById("inputFieldFilter").value.trim().toLowerCase();
    var fields = state.currentDoc.fields || [];

    var smartWrap = document.getElementById("smartCardsContainer");
    var allWrap = document.getElementById("allFieldsContainer");

    if (state.viewMode === "smart") {
      smartWrap.classList.remove("hidden");
      allWrap.classList.add("hidden");
      smartWrap.innerHTML = "";

      var smartList = fields.filter(function (f) {
        if (!f.isSmartTrainer && fields.length > 16) return false;
        if (!filter) return true;
        return (f.label + " " + f.path + " " + f.category).toLowerCase().indexOf(filter) >= 0;
      });

      if (smartList.length === 0) smartList = fields.slice(0, 24);

      smartList.forEach(function (f) {
        var curVal = state.pendingEdits.hasOwnProperty(f.id) ? state.pendingEdits[f.id] : f.value;
        var card = document.createElement("div");
        card.className = "smart-card" + (state.pendingEdits.hasOwnProperty(f.id) ? " modified" : "");

        card.innerHTML =
          '<div class="smart-cat">' + esc(f.category) + ' &bull; ' + esc(f.valueType.toUpperCase()) + '</div>' +
          '<div class="smart-label">' + esc(f.label) + '</div>' +
          '<div class="smart-path">' + esc(f.path) + '</div>' +
          '<div class="smart-input-row"></div>';

        var row = card.querySelector(".smart-input-row");
        if (f.valueType === "bool") {
          var sel = document.createElement("select");
          sel.className = "input input-sm";
          sel.innerHTML = '<option value="true">TRUE (ENABLED)</option><option value="false">FALSE (OFF)</option>';
          sel.value = curVal === "true" ? "true" : "false";
          sel.onchange = function () {
            recordFieldEdit(f.id, sel.value);
            card.classList.add("modified");
          };
          row.appendChild(sel);
        } else {
          var inp = document.createElement("input");
          inp.type = "text";
          inp.className = "input input-sm";
          inp.value = curVal;
          inp.oninput = function () {
            recordFieldEdit(f.id, inp.value);
            card.classList.add("modified");
          };
          row.appendChild(inp);

          if (f.valueType === "int" || f.valueType === "float") {
            var btnAdd = document.createElement("button");
            btnAdd.className = "btn btn-sm btn-ghost";
            btnAdd.textContent = "+" + (f.quickAdd || 1000);
            btnAdd.onclick = function () {
              var base = parseFloat(inp.value) || 0;
              var next = f.valueType === "int" ? Math.round(base + (f.quickAdd || 1000)) : (base + (f.quickAdd || 100));
              inp.value = String(next);
              recordFieldEdit(f.id, inp.value);
              card.classList.add("modified");
            };
            row.appendChild(btnAdd);

            var btnMax = document.createElement("button");
            btnMax.className = "btn btn-sm btn-accent";
            btnMax.textContent = "MAX";
            btnMax.onclick = function () {
              inp.value = String(f.suggestedMax || 999999);
              recordFieldEdit(f.id, inp.value);
              card.classList.add("modified");
            };
            row.appendChild(btnMax);
          }
        }
        smartWrap.appendChild(card);
      });
    } else {
      smartWrap.classList.add("hidden");
      allWrap.classList.remove("hidden");
      var tbody = document.getElementById("allFieldsBody");
      tbody.innerHTML = "";

      fields.forEach(function (f) {
        if (filter && (f.label + " " + f.path + " " + f.category).toLowerCase().indexOf(filter) < 0) return;
        var curVal = state.pendingEdits.hasOwnProperty(f.id) ? state.pendingEdits[f.id] : f.value;
        var tr = document.createElement("tr");
        tr.innerHTML =
          '<td><span class="chip chip-cyan">' + esc(f.category) + '</span></td>' +
          '<td style="font-family:var(--font-mono);font-size:11.5px;">' + esc(f.path) + '</td>' +
          '<td>' + esc(f.valueType) + '</td>' +
          '<td><input type="text" class="input input-sm" value="' + escAttr(curVal) + '" /></td>' +
          '<td><button class="btn btn-sm btn-ghost">MAX</button></td>';

        var inp = tr.querySelector("input");
        inp.oninput = function () { recordFieldEdit(f.id, inp.value); };
        tr.querySelector("button").onclick = function () {
          if (f.valueType === "bool") inp.value = "true";
          else inp.value = String(f.suggestedMax || 999999);
          recordFieldEdit(f.id, inp.value);
        };
        tbody.appendChild(tr);
      });
    }
  }

  document.getElementById("btnSaveChanges").onclick = function () {
    if (!state.currentDoc) return;
    if (Object.keys(state.pendingEdits).length === 0) {
      toast("No modified values yet — adjust any card or click MAX first!");
      return;
    }
    api("/api/save/apply", {
      documentId: state.currentDoc.documentId,
      updates: state.pendingEdits
    }).then(function (res) {
      if (!res.ok) {
        toast("Save failed: " + res.error, true);
        return;
      }
      state.currentDoc = res.document;
      state.pendingEdits = {};
      renderDocumentFields();
      loadStatusAndProfiles();
      toast("Saved cleanly! Pre-edit SHA-256 backup stored in Time-Machine Vault.");
    });
  };

  document.getElementById("btnViewSmart").onclick = function () {
    state.viewMode = "smart";
    this.classList.add("active");
    document.getElementById("btnViewAll").classList.remove("active");
    renderDocumentFields();
  };
  document.getElementById("btnViewAll").onclick = function () {
    state.viewMode = "all";
    this.classList.add("active");
    document.getElementById("btnViewSmart").classList.remove("active");
    renderDocumentFields();
  };
  document.getElementById("inputFieldFilter").oninput = renderDocumentFields;

  // Drag & drop + Browse bindings
  var dropZone = document.getElementById("dropZone");
  var hiddenInput = document.getElementById("hiddenFileInput");
  dropZone.onclick = function () { browseNativeSaveFile("", ""); };
  dropZone.ondragover = function (e) { e.preventDefault(); dropZone.classList.add("dragover"); };
  dropZone.ondragleave = function () { dropZone.classList.remove("dragover"); };
  dropZone.ondrop = function (e) {
    e.preventDefault();
    dropZone.classList.remove("dragover");
    if (e.dataTransfer.files && e.dataTransfer.files.length > 0) {
      handleDroppedFile(e.dataTransfer.files[0]);
    }
  };
  hiddenInput.onchange = function () {
    if (hiddenInput.files && hiddenInput.files.length > 0) handleDroppedFile(hiddenInput.files[0]);
  };

  document.getElementById("btnBrowseSave").onclick = function () { browseNativeSaveFile("", ""); };
  document.getElementById("btnOpenFileQuick").onclick = function () { browseNativeSaveFile("", ""); };
  document.getElementById("btnQuickScanPc").onclick = function () {
    switchTab("hub");
    refreshDiscoveredSaves();
    toast("Scanned local PC directories & sample sandbox saves.");
  };
  document.getElementById("btnRefreshDiscover").onclick = refreshDiscoveredSaves;

  document.getElementById("btnCrackEs3Modal").onclick = function () {
    if (!state.currentDoc) {
      toast("Attempt or select an encrypted .es3 save file path first, then select the Unity game folder.", true);
      return;
    }
    api("/api/save/browse-folder").then(function (fRes) {
      if (!fRes.ok || !fRes.folderPath) return;
      toast("Scanning Unity assemblies for ES3 encryption password...");
      api("/api/save/crack-es3", {
        gameFolderPath: fRes.folderPath,
        sampleEs3Path: state.currentDoc.filePath
      }).then(function (cRes) {
        if (cRes.ok && cRes.key) {
          document.getElementById("inputEs3Pass").value = cRes.key;
          toast("Key extracted: " + cRes.key);
          openSaveByPath(state.currentDoc.filePath, "");
        } else {
          toast(cRes.message || "No matching ES3 password found.", true);
        }
      });
    });
  };

  // =========================================================================
  // LIVE WIN64 MEMORY TRAINER
  // =========================================================================
  function refreshProcesses() {
    var showAll = document.getElementById("chkShowAllProcs").checked;
    api("/api/trainer/processes", { showAll: showAll }).then(function (res) {
      if (!res.ok) return;
      state.processes = res.processes || [];
      var sel = document.getElementById("selectProcess");
      sel.innerHTML = "";
      if (state.processes.length === 0) {
        sel.innerHTML = '<option value="0">-- No active game windows found (tick Show background apps) --</option>';
        return;
      }
      state.processes.forEach(function (p) {
        var opt = document.createElement("option");
        opt.value = p.pid;
        var tag = p.safetyStatus === "BLOCKED_ANTICHEAT" ? "[BLOCKED] " : "[SAFE] ";
        var title = p.windowTitle ? (" — " + p.windowTitle) : "";
        opt.textContent = tag + p.name + ".exe (PID " + p.pid + ", " + p.memoryMb + " MB)" + title;
        sel.appendChild(opt);
      });
      onProcessSelectionChanged();
    });
  }

  function onProcessSelectionChanged() {
    var pid = parseInt(document.getElementById("selectProcess").value, 10) || 0;
    state.selectedPid = pid;
    var proc = null;
    for (var i = 0; i < state.processes.length; i++) {
      if (state.processes[i].pid === pid) { proc = state.processes[i]; break; }
    }
    var banner = document.getElementById("procSafetyBanner");
    if (!proc) {
      banner.className = "safety-banner";
      banner.textContent = "Select a running offline game process above.";
      return;
    }
    if (proc.safetyStatus === "BLOCKED_ANTICHEAT") {
      banner.className = "safety-banner blocked";
      banner.textContent = "ETHICAL SHIELD BLOCKED: " + proc.safetyReason;
    } else {
      banner.className = "safety-banner safe";
      banner.textContent = "SAFE TO ATTACH: " + proc.name + ".exe — " + proc.safetyReason;
    }

    if (proc.matchedProfileId) {
      for (var j = 0; j < state.profiles.length; j++) {
        if (state.profiles[j].id === proc.matchedProfileId) {
          showProfileTrainerPresets(state.profiles[j]);
          break;
        }
      }
    }
  }

  function showProfileTrainerPresets(profile) {
    var box = document.getElementById("trainerPresetsBox");
    var list = document.getElementById("trainerPresetsList");
    if (!profile || !profile.trainerPresets || profile.trainerPresets.length === 0) {
      box.classList.add("hidden");
      return;
    }
    box.classList.remove("hidden");
    document.getElementById("trainerPresetsTitle").textContent = profile.title.toUpperCase() + " — GUIDED TRAINER PRESETS";
    list.innerHTML = "";

    profile.trainerPresets.forEach(function (tp) {
      var row = document.createElement("div");
      row.className = "preset-row";
      row.innerHTML =
        '<div>' +
          '<strong><kbd>' + esc(tp.hotkey) + '</kbd> ' + esc(tp.label) + '</strong>' +
          '<div style="color:var(--text-muted);font-size:11px;margin-top:2px;">' + esc(tp.description) + '</div>' +
        '</div>' +
        '<button class="btn btn-sm btn-ghost">Prep Scanner</button>';
      row.querySelector("button").onclick = function () {
        document.getElementById("scanValueType").value = tp.valueType || "int32";
        document.getElementById("manualCheatLabel").value = tp.label;
        document.getElementById("manualCheatVal").value = tp.defaultValue;
        document.getElementById("manualCheatKey").value = tp.hotkey || "F1";
        toast("Scanner pre-configured for " + tp.label + " (" + tp.valueType + ")");
      };
      list.appendChild(row);
    });
  }

  document.getElementById("selectProcess").onchange = onProcessSelectionChanged;
  document.getElementById("chkShowAllProcs").onchange = refreshProcesses;
  document.getElementById("btnRefreshProcs").onclick = refreshProcesses;

  document.getElementById("btnFirstScan").onclick = function () {
    var pid = parseInt(document.getElementById("selectProcess").value, 10) || 0;
    var val = document.getElementById("scanInputValue").value.trim();
    var vType = document.getElementById("scanValueType").value;
    if (!pid || !val) {
      toast("Select a running game process and enter a numeric value to scan.", true);
      return;
    }
    toast("Scanning live process memory...");
    api("/api/trainer/scan-first", { pid: pid, valueType: vType, value: val }).then(function (res) {
      if (!res.ok) { toast(res.error, true); return; }
      renderScanHits(res.hits || [], res.totalHits || 0);
      toast("First Scan complete: " + res.totalHits + " matching addresses.");
    });
  };

  document.getElementById("btnNextScan").onclick = function () {
    var mode = document.getElementById("scanMode").value;
    var val = document.getElementById("scanInputValue").value.trim();
    api("/api/trainer/scan-next", { mode: mode, value: val }).then(function (res) {
      if (!res.ok) { toast(res.error, true); return; }
      renderScanHits(res.hits || [], res.totalHits || 0);
      toast("Next Scan narrowed down to " + res.totalHits + " addresses!");
    });
  };

  function renderScanHits(hits, total) {
    document.getElementById("scanHitCounter").textContent = total + " Hits";
    var tbody = document.getElementById("scanHitsBody");
    tbody.innerHTML = "";
    if (hits.length === 0) {
      tbody.innerHTML = '<tr><td colspan="4" class="muted-cell">0 matching addresses. Start a New First Scan.</td></tr>';
      return;
    }
    hits.forEach(function (h) {
      var tr = document.createElement("tr");
      tr.innerHTML =
        '<td style="font-family:var(--font-mono);color:var(--cyan);">' + esc(h.addressHex) + '</td>' +
        '<td>' + esc(h.valueType) + '</td>' +
        '<td><strong>' + esc(h.currentValue) + '</strong></td>' +
        '<td><button class="btn btn-sm btn-accent">+ Freeze / Bind</button></td>';
      tr.querySelector("button").onclick = function () {
        var pid = parseInt(document.getElementById("selectProcess").value, 10) || 0;
        var lbl = document.getElementById("manualCheatLabel").value.trim() || ("Locked " + h.valueType.toUpperCase() + " @ " + h.addressHex);
        var lockVal = document.getElementById("manualCheatVal").value.trim() || h.currentValue;
        var hk = document.getElementById("manualCheatKey").value || "F1";
        api("/api/trainer/cheat-add", {
          pid: pid,
          label: lbl,
          address: h.addressHex,
          valueType: h.valueType,
          targetValue: lockVal,
          freeze: true,
          hotkey: hk
        }).then(function (res) {
          if (!res.ok) { toast(res.error, true); return; }
          state.activeCheats = res.activeCheats || [];
          renderActiveCheats();
          toast("Activated " + lbl + " on hotkey [" + hk + "]!");
        });
      };
      tbody.appendChild(tr);
    });
  }

  document.getElementById("btnAddManualCheat").onclick = function () {
    var pid = parseInt(document.getElementById("selectProcess").value, 10) || 0;
    var lbl = document.getElementById("manualCheatLabel").value.trim() || "Custom Lock";
    var addr = document.getElementById("manualCheatAddr").value.trim();
    var val = document.getElementById("manualCheatVal").value.trim();
    var hk = document.getElementById("manualCheatKey").value;
    var vType = document.getElementById("scanValueType").value;
    if (!pid || !addr || !val) {
      toast("Select a process and fill Address + Lock Value.", true);
      return;
    }
    api("/api/trainer/cheat-add", {
      pid: pid, label: lbl, address: addr, valueType: vType, targetValue: val, freeze: true, hotkey: hk
    }).then(function (res) {
      if (!res.ok) { toast(res.error, true); return; }
      state.activeCheats = res.activeCheats || [];
      renderActiveCheats();
      toast("Cheat bound to [" + hk + "]!");
    });
  };

  function renderActiveCheats() {
    var box = document.getElementById("activeCheatsList");
    box.innerHTML = "";
    var bCheats = document.getElementById("badgeCheats");
    bCheats.classList.toggle("hidden", state.activeCheats.length === 0);
    bCheats.textContent = state.activeCheats.length;

    if (state.activeCheats.length === 0) {
      box.innerHTML = '<div class="empty-state" style="padding:24px;">No active memory locks yet. Scan a stat on the left and click <strong>+ Freeze / Bind</strong>.</div>';
      return;
    }

    state.activeCheats.forEach(function (c) {
      var row = document.createElement("div");
      row.className = "cheat-row" + (c.isFrozen ? " frozen" : "");
      row.innerHTML =
        '<div>' +
          '<div><kbd>' + esc(c.hotkey || "--") + '</kbd> <strong>' + esc(c.label) + '</strong></div>' +
          '<div style="font-size:11px;color:var(--text-muted);margin-top:3px;font-family:var(--font-mono);">' +
            esc(c.processName) + '.exe &bull; ' + esc(c.addressHex) + ' (' + esc(c.valueType) + ')' +
          '</div>' +
        '</div>' +
        '<div style="display:flex;gap:6px;align-items:center;">' +
          '<input type="text" class="input input-sm" style="width:95px;" value="' + escAttr(c.targetValue) + '" />' +
          '<button class="btn btn-sm ' + (c.isFrozen ? "btn-accent" : "btn-ghost") + '">' + (c.isFrozen ? "LOCKED" : "OFF") + '</button>' +
          '<button class="btn btn-sm btn-ghost" title="Remove">&times;</button>' +
        '</div>';

      var inp = row.querySelector("input");
      var btns = row.querySelectorAll("button");
      btns[0].onclick = function () {
        api("/api/trainer/cheat-toggle", { id: c.id, targetValue: inp.value }).then(function (res) {
          if (res.ok) { state.activeCheats = res.activeCheats; renderActiveCheats(); }
        });
      };
      inp.onchange = function () {
        api("/api/trainer/cheat-toggle", { id: c.id, freeze: c.isFrozen, targetValue: inp.value }).then(function (res) {
          if (res.ok) { state.activeCheats = res.activeCheats; renderActiveCheats(); toast("Updated lock value to " + inp.value); }
        });
      };
      btns[1].onclick = function () {
        api("/api/trainer/cheat-remove", { id: c.id }).then(function (res) {
          if (res.ok) { state.activeCheats = res.activeCheats; renderActiveCheats(); }
        });
      };
      box.appendChild(row);
    });
  }

  // =========================================================================
  // TIME-MACHINE SAVE VAULT
  // =========================================================================
  function refreshVault() {
    api("/api/timemachine/list").then(function (res) {
      if (!res.ok) return;
      var snaps = res.snapshots || [];
      document.getElementById("badgeSnaps").textContent = snaps.length;
      if (res.watchedPath && !document.getElementById("inputWatchPath").value) {
        document.getElementById("inputWatchPath").value = res.watchedPath;
      }
      var grid = document.getElementById("vaultList");
      grid.innerHTML = "";
      if (snaps.length === 0) {
        grid.innerHTML = '<div class="empty-state" style="grid-column:1/-1;padding:26px;">Vault is empty. Any Save Studio edit or <kbd>F5</kbd> Quick Snapshot will appear here with SHA-256 verification.</div>';
        return;
      }
      snaps.forEach(function (s) {
        var card = document.createElement("div");
        card.className = "vault-card";
        card.innerHTML =
          '<div style="display:flex;justify-content:space-between;align-items:center;">' +
            '<strong>' + esc(s.label) + '</strong>' +
            '<span class="chip chip-violet">' + (s.isDirectoryZip ? "FOLDER ZIP" : "FILE BAK") + '</span>' +
          '</div>' +
          '<div style="font-size:11px;color:var(--text-muted);">' + esc(s.createdAt) + ' &bull; ' + formatBytes(s.sizeBytes) + ' &bull; SHA256 <code>' + esc(s.sha256Short) + '</code></div>' +
          '<div style="font-size:11px;color:var(--text-muted);font-family:var(--font-mono);word-break:break-all;">' + esc(s.sourcePath) + '</div>' +
          '<div style="margin-top:4px;"><button class="btn btn-sm btn-primary">&#9194; Rewind &amp; Restore This State</button></div>';

        card.querySelector("button").onclick = function () {
          api("/api/timemachine/restore", { id: s.id }).then(function (rRes) {
            if (!rRes.ok) { toast("Restore failed: " + rRes.error, true); return; }
            toast("Time Rewound! Restored " + s.label);
          });
        };
        grid.appendChild(card);
      });
    });
  }

  document.getElementById("btnPresetRepoWatch").onclick = function () {
    document.getElementById("inputWatchPath").value = "%USERPROFILE%\\AppData\\LocalLow\\semiwork\\Repo\\saves";
  };
  document.getElementById("btnPresetAotWatch").onclick = function () {
    document.getElementById("inputWatchPath").value = "%USERPROFILE%\\Documents\\KoeiTecmo\\Attack on Titan2_AOT2\\SAVEDATA";
  };
  document.getElementById("btnBrowseWatchFolder").onclick = function () {
    api("/api/save/browse-folder").then(function (res) {
      if (res.ok && res.folderPath) document.getElementById("inputWatchPath").value = res.folderPath;
    });
  };
  document.getElementById("btnArmWatcher").onclick = function () {
    var path = document.getElementById("inputWatchPath").value.trim();
    var auto = document.getElementById("chkAutoWatch").checked;
    if (!path) { toast("Enter or browse a folder path first.", true); return; }
    api("/api/timemachine/watch", { targetPath: path, autoWatch: auto }).then(function (res) {
      if (!res.ok) { toast(res.error, true); return; }
      toast("Armed F5 Quick-Save & F9 Rewind for: " + res.watchedPath);
    });
  };
  document.getElementById("btnSnapshotNow").onclick = function () {
    var path = document.getElementById("inputWatchPath").value.trim();
    if (!path) { toast("Enter or arm a save file/folder path first.", true); return; }
    api("/api/timemachine/snapshot", { targetPath: path, label: "Manual Studio Snapshot" }).then(function (res) {
      if (!res.ok) { toast(res.error, true); return; }
      refreshVault();
      toast("Snapshot created (" + res.snapshot.sha256Short + ")!");
    });
  };
  document.getElementById("btnRefreshVault").onclick = refreshVault;

  document.getElementById("btnShutdown").onclick = function () {
    api("/api/app/shutdown", {}).then(function () {
      window.close();
    });
  };

  function esc(s) {
    return String(s == null ? "" : s)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;");
  }
  function escAttr(s) {
    return esc(s).replace(/"/g, "&quot;");
  }
  function formatBytes(b) {
    if (!b || b < 1024) return (b || 0) + " B";
    if (b < 1024 * 1024) return (b / 1024).toFixed(1) + " KB";
    return (b / (1024 * 1024)).toFixed(2) + " MB";
  }

  // Initial boot + 1.5s live hotkey status poller
  loadStatusAndProfiles();
  refreshDiscoveredSaves();
  setInterval(loadStatusAndProfiles, 1800);
})();

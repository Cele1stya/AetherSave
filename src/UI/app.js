(function () {
  "use strict";

  var state = {
    profiles: [],
    discoveredSaves: [],
    selectedGameFilter: "ALL",
    currentDoc: null,
    edits: {},
    editMode: "smart",
    processes: [],
    attachedProc: null,
    activeCheats: [],
    lastHotkey: ""
  };

  function api(url, body) {
    var opts = {
      method: body ? "POST" : "GET",
      headers: { "Content-Type": "application/json" }
    };
    if (body) opts.body = JSON.stringify(body);
    return fetch(url, opts).then(function (r) { return r.json(); });
  }

  function notify(msg, isErr) {
    var area = document.getElementById("toastArea");
    var el = document.createElement("div");
    el.className = "toast" + (isErr ? " err" : "");
    el.textContent = msg;
    area.appendChild(el);
    setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 3200);
  }

  // =========================================================================
  // NAVIGASI MENU UTAMA & SUB-MENU
  // =========================================================================
  function openMainMenu(menuId) {
    var items = document.querySelectorAll(".menu-item");
    for (var i = 0; i < items.length; i++) {
      items[i].classList.toggle("active", items[i].getAttribute("data-main") === menuId);
    }
    var pages = document.querySelectorAll(".main-page");
    for (var j = 0; j < pages.length; j++) {
      pages[j].classList.toggle("active", pages[j].id === "main-" + menuId);
    }
    if (menuId === "trainer" && !state.attachedProc) loadRunningGames();
    if (menuId === "backup") loadSnapshots();
  }

  function openSaveSubView(viewId) {
    var tabs = document.querySelectorAll(".subtab");
    for (var i = 0; i < tabs.length; i++) {
      tabs[i].classList.toggle("active", tabs[i].getAttribute("data-saveview") === viewId);
    }
    var views = document.querySelectorAll(".subview");
    for (var j = 0; j < views.length; j++) {
      views[j].classList.toggle("active", views[j].id === "saveview-" + viewId);
    }
  }

  var menuBtns = document.querySelectorAll(".menu-item");
  for (var m = 0; m < menuBtns.length; m++) {
    menuBtns[m].onclick = function () { openMainMenu(this.getAttribute("data-main")); };
  }

  var subBtns = document.querySelectorAll(".subtab");
  for (var s = 0; s < subBtns.length; s++) {
    subBtns[s].onclick = function () {
      if (!this.disabled) openSaveSubView(this.getAttribute("data-saveview"));
    };
  }

  // =========================================================================
  // MENU 1: SAVE EDITOR — HASIL SCAN RAPI PER GAME & PATH JELAS
  // =========================================================================
  function scanLocalSaves() {
    api("/api/discover").then(function (res) {
      if (!res.ok) return;
      state.discoveredSaves = res.saves || [];
      state.selectedGameFilter = "ALL";
      renderGameFilterPills();
      renderDiscoveredGroups();
    });
  }

  function renderGameFilterPills() {
    var bar = document.getElementById("gameFilterBar");
    bar.innerHTML = "";
    var games = [];
    state.discoveredSaves.forEach(function (s) {
      if (games.indexOf(s.gameTitle) < 0) games.push(s.gameTitle);
    });

    if (games.length <= 1) return; // Tidak perlu filter kalau cuma 1 game

    var allBtn = document.createElement("button");
    allBtn.className = "pill" + (state.selectedGameFilter === "ALL" ? " active" : "");
    allBtn.textContent = "Semua Game (" + state.discoveredSaves.length + ")";
    allBtn.onclick = function () {
      state.selectedGameFilter = "ALL";
      renderGameFilterPills();
      renderDiscoveredGroups();
    };
    bar.appendChild(allBtn);

    games.forEach(function (g) {
      var btn = document.createElement("button");
      btn.className = "pill" + (state.selectedGameFilter === g ? " active" : "");
      btn.textContent = g;
      btn.onclick = function () {
        state.selectedGameFilter = g;
        renderGameFilterPills();
        renderDiscoveredGroups();
      };
      bar.appendChild(btn);
    });
  }

  function renderDiscoveredGroups() {
    var box = document.getElementById("scanResultsContainer");
    box.innerHTML = "";

    var list = state.discoveredSaves.filter(function (s) {
      return state.selectedGameFilter === "ALL" || s.gameTitle === state.selectedGameFilter;
    });

    if (list.length === 0) {
      box.innerHTML =
        '<div class="panel-card empty-note">' +
          'Belum ada file save otomatis yang ditemukan di folder standar PC kamu.<br/>' +
          'Klik tab <b>2. Drag / Pilih File Manual</b> di atas untuk memilih file save dari folder mana saja.' +
        '</div>';
      return;
    }

    // Kelompokkan per Nama Game agar rapi dan tidak membingungkan
    var grouped = {};
    var groupOrder = [];
    list.forEach(function (s) {
      if (!grouped[s.gameTitle]) {
        grouped[s.gameTitle] = [];
        groupOrder.push(s.gameTitle);
      }
      grouped[s.gameTitle].push(s);
    });

    groupOrder.forEach(function (gTitle) {
      var items = grouped[gTitle];
      var grp = document.createElement("div");
      grp.className = "game-group";
      grp.innerHTML =
        '<div class="game-group-header">' +
          '<span class="game-group-title">&#127918; ' + esc(gTitle) + '</span>' +
          '<span class="tag">' + items.length + ' file ditemukan</span>' +
        '</div>' +
        '<div class="group-body"></div>';

      var body = grp.querySelector(".group-body");
      items.forEach(function (item) {
        var isSettings = item.kindBadge && item.kindBadge.indexOf("Settings") >= 0;
        var badgeClass = isSettings ? "tag tag-muted" : "tag tag-green";

        var row = document.createElement("div");
        row.className = "save-item-row";
        row.innerHTML =
          '<div class="save-item-main">' +
            '<div class="save-item-name">' +
              '<span>' + esc(item.fileName) + '</span>' +
              '<span class="' + badgeClass + '">' + esc(item.kindBadge || "Save Data") + '</span>' +
            '</div>' +
            '<div class="path-text">Lokasi: ' + esc(item.filePath) + '</div>' +
            '<div class="save-item-sub">Diubah: ' + esc(item.lastModified) + ' &bull; Ukuran: ' + fmtBytes(item.sizeBytes) + '</div>' +
          '</div>' +
          '<div class="save-item-actions">' +
            '<button class="btn btn-sm btn-secondary btn-reveal">Buka Folder</button>' +
            '<button class="btn btn-sm btn-primary btn-edit">Edit Save &rarr;</button>' +
          '</div>';

        row.querySelector(".btn-reveal").onclick = function () {
          api("/api/save/reveal", { path: item.filePath });
        };
        row.querySelector(".btn-edit").onclick = function () {
          openSaveFile(item.filePath, item.profileId || "");
        };
        body.appendChild(row);
      });

      box.appendChild(grp);
    });
  }

  document.getElementById("btnRescanSaves").onclick = function () {
    scanLocalSaves();
    notify("Scan ulang selesai.");
  };

  // Manual Pick & Drag-Drop
  document.getElementById("btnPickFileManual").onclick = function () {
    api("/api/save/browse", { initialDir: "" }).then(function (res) {
      if (res.ok && res.filePath) openSaveFile(res.filePath, "");
    });
  };

  var dropArea = document.getElementById("dropArea");
  dropArea.ondragover = function (e) { e.preventDefault(); dropArea.classList.add("dragover"); };
  dropArea.ondragleave = function () { dropArea.classList.remove("dragover"); };
  dropArea.ondrop = function (e) {
    e.preventDefault();
    dropArea.classList.remove("dragover");
    if (!e.dataTransfer.files || e.dataTransfer.files.length === 0) return;
    var f = e.dataTransfer.files[0];
    var reader = new FileReader();
    reader.onload = function () {
      var b64 = reader.result.split(",")[1];
      var pass = document.getElementById("inputCustomPass").value.trim();
      api("/api/save/open", { fileName: f.name, base64Data: b64, password: pass }).then(function (res) {
        if (!res.ok) { notify("Gagal membuka file: " + res.error, true); return; }
        showLoadedSave(res.document);
      });
    };
    reader.readAsDataURL(f);
  };

  function openSaveFile(filePath, profileId) {
    var pass = document.getElementById("inputCustomPass").value.trim();
    api("/api/save/open", { filePath: filePath, password: pass, profileId: profileId || "" }).then(function (res) {
      if (!res.ok) {
        notify("Gagal membaca file save: " + res.error, true);
        return;
      }
      showLoadedSave(res.document);
    });
  }

  function showLoadedSave(doc) {
    state.currentDoc = doc;
    state.edits = {};
    var editTab = document.getElementById("tabEditSaveBtn");
    editTab.disabled = false;

    document.getElementById("lblActiveFileName").textContent = doc.fileName;
    document.getElementById("lblActiveFormat").textContent = doc.formatBadge;
    document.getElementById("lblActiveFilePath").textContent = doc.filePath;

    renderFieldsList();
    openSaveSubView("edit");
  }

  document.getElementById("btnBackToScan").onclick = function () {
    openSaveSubView("scan");
  };

  document.getElementById("btnModeSmart").onclick = function () {
    state.editMode = "smart";
    this.classList.add("active");
    document.getElementById("btnModeAll").classList.remove("active");
    renderFieldsList();
  };
  document.getElementById("btnModeAll").onclick = function () {
    state.editMode = "all";
    this.classList.add("active");
    document.getElementById("btnModeSmart").classList.remove("active");
    renderFieldsList();
  };
  document.getElementById("inputSearchField").oninput = renderFieldsList;

  function renderFieldsList() {
    if (!state.currentDoc) return;
    var box = document.getElementById("fieldsEditorContainer");
    box.innerHTML = "";
    var q = document.getElementById("inputSearchField").value.trim().toLowerCase();
    var all = state.currentDoc.fields || [];

    var filtered = all.filter(function (f) {
      if (state.editMode === "smart" && !f.isSmartTrainer) return false;
      if (!q) return true;
      return (f.label + " " + f.path + " " + f.category).toLowerCase().indexOf(q) >= 0;
    });

    // Kalau file seperti MetaSave hanya berisi setting/warna (tidak ada uang/HP), otomatis tampilkan isinya dengan penjelasan ramah
    if (filtered.length === 0 && state.editMode === "smart" && !q) {
      var info = document.createElement("div");
      info.className = "preset-bar";
      info.innerHTML = "File ini tidak memiliki stat Uang/HP/Level (kemungkinan file Pengaturan/Kosmetik). Menampilkan seluruh isi data file:";
      box.appendChild(info);
      filtered = all;
    }

    if (filtered.length === 0) {
      box.innerHTML = '<div class="panel-card empty-note">Tidak ada data yang cocok dengan pencarian.</div>';
      return;
    }

    filtered.forEach(function (f) {
      var val = state.edits.hasOwnProperty(f.id) ? state.edits[f.id] : f.value;
      var row = document.createElement("div");
      row.className = "field-row" + (state.edits.hasOwnProperty(f.id) ? " edited" : "");
      row.innerHTML =
        '<div class="field-meta">' +
          '<div class="field-title">' + esc(f.label) + '</div>' +
          '<div class="field-sub">' + esc(f.category) + ' &bull; ' + esc(f.path) + '</div>' +
        '</div>' +
        '<div class="field-controls"></div>';

      var ctrl = row.querySelector(".field-controls");
      if (f.valueType === "bool") {
        var sel = document.createElement("select");
        sel.className = "input";
        sel.innerHTML = '<option value="true">Aktif (True)</option><option value="false">Mati (False)</option>';
        sel.value = val === "true" ? "true" : "false";
        sel.onchange = function () {
          state.edits[f.id] = sel.value;
          row.classList.add("edited");
        };
        ctrl.appendChild(sel);
      } else {
        var inp = document.createElement("input");
        inp.type = "text";
        inp.className = "input";
        inp.value = val;
        inp.oninput = function () {
          state.edits[f.id] = inp.value;
          row.classList.add("edited");
        };
        ctrl.appendChild(inp);

        if (f.valueType === "int" || f.valueType === "float") {
          var btnPlus = document.createElement("button");
          btnPlus.className = "btn btn-sm btn-secondary";
          btnPlus.textContent = "+" + (f.quickAdd || 1000);
          btnPlus.onclick = function () {
            var cur = parseFloat(inp.value) || 0;
            var next = f.valueType === "int" ? Math.round(cur + (f.quickAdd || 1000)) : (cur + (f.quickAdd || 100));
            inp.value = String(next);
            state.edits[f.id] = inp.value;
            row.classList.add("edited");
          };
          ctrl.appendChild(btnPlus);

          var btnMax = document.createElement("button");
          btnMax.className = "btn btn-sm btn-primary";
          btnMax.textContent = "MAX";
          btnMax.onclick = function () {
            inp.value = String(f.suggestedMax || 999999);
            state.edits[f.id] = inp.value;
            row.classList.add("edited");
          };
          ctrl.appendChild(btnMax);
        }
      }
      box.appendChild(row);
    });
  }

  document.getElementById("btnSaveFile").onclick = function () {
    if (!state.currentDoc) return;
    if (Object.keys(state.edits).length === 0) {
      notify("Belum ada angka yang diubah.");
      return;
    }
    api("/api/save/apply", {
      documentId: state.currentDoc.documentId,
      updates: state.edits
    }).then(function (res) {
      if (!res.ok) { notify("Gagal menyimpan: " + res.error, true); return; }
      state.currentDoc = res.document;
      state.edits = {};
      renderFieldsList();
      notify("Berhasil disimpan! File asli otomatis di-backup.");
    });
  };

  document.getElementById("btnAutoCrackKey").onclick = function () {
    if (!state.currentDoc) {
      notify("Pilih file .es3 dulu, lalu gunakan tombol ini untuk memilih folder instalasi gamenya.", true);
      return;
    }
    api("/api/save/browse-folder").then(function (f) {
      if (!f.ok || !f.folderPath) return;
      api("/api/save/crack-es3", { gameFolderPath: f.folderPath, sampleEs3Path: state.currentDoc.filePath }).then(function (c) {
        if (c.ok && c.key) {
          document.getElementById("inputCustomPass").value = c.key;
          notify("Password ditemukan: " + c.key);
          openSaveFile(state.currentDoc.filePath, "");
        } else {
          notify("Password tidak ditemukan di folder tersebut.", true);
        }
      });
    });
  };

  // Batch Unlock Flag Galeri/CG langsung di Save Editor
  document.getElementById("btnBatchUnlockSave").onclick = function () {
    if (!state.currentDoc) return;
    api("/api/save/batch-unlock-gallery", { documentId: state.currentDoc.documentId }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      var count = res.unlockedCount || 0;
      if (count === 0) {
        notify("Tidak ditemukan flag CG/Galeri yang masih terkunci di file ini (atau semua sudah terbuka).");
        return;
      }
      var upd = res.updates || {};
      for (var k in upd) {
        if (upd.hasOwnProperty(k)) state.edits[k] = upd[k];
      }
      state.editMode = "all";
      document.getElementById("btnModeAll").classList.add("active");
      document.getElementById("btnModeSmart").classList.remove("active");
      renderFieldsList();
      notify(count + " flag Galeri/CG/Switch dicentang! Klik 'Simpan Perubahan' untuk menyimpan.");
    });
  };

  // =========================================================================
  // MENU BUKA GALERI & CG (REN'PY, RPG MAKER, TYRANOSCRIPT, UNITY REGISTRY)
  // =========================================================================
  var currentInspectedFolder = "";

  function inspectSelectedGameFolder(folderPath) {
    if (!folderPath) { notify("Pilih atau isi lokasi folder game dulu.", true); return; }
    api("/api/gallery/inspect-folder", { folderPath: folderPath }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      currentInspectedFolder = res.folderPath;
      document.getElementById("galleryInspectCard").classList.remove("hidden");
      document.getElementById("lblGalGameName").textContent = res.gameName;
      document.getElementById("lblGalEngine").textContent = res.engineBadge;
      document.getElementById("lblGalSummary").textContent = res.summary;
      document.getElementById("lblGalTarget").textContent = "Target: " + res.targetPath;

      var btnRem = document.getElementById("btnRemoveRenpyUnlock");
      btnRem.classList.toggle("hidden", !(res.engineId === "renpy" && res.unlockerActive));
    });
  }

  document.getElementById("btnBrowseGalleryFolder").onclick = function () {
    api("/api/save/browse-folder").then(function (r) {
      if (r.ok && r.folderPath) {
        document.getElementById("inpGalleryFolder").value = r.folderPath;
        inspectSelectedGameFolder(r.folderPath);
      }
    });
  };

  document.getElementById("btnCheckGalleryFolder").onclick = function () {
    inspectSelectedGameFolder(document.getElementById("inpGalleryFolder").value.trim());
  };

  document.getElementById("btnRunFolderUnlock").onclick = function () {
    var folder = currentInspectedFolder || document.getElementById("inpGalleryFolder").value.trim();
    if (!folder) return;
    api("/api/gallery/unlock-folder", { folderPath: folder, remove: false }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      notify(res.message);
      inspectSelectedGameFolder(folder);
    });
  };

  document.getElementById("btnRemoveRenpyUnlock").onclick = function () {
    if (!currentInspectedFolder) return;
    api("/api/gallery/unlock-folder", { folderPath: currentInspectedFolder, remove: true }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      notify(res.message);
      inspectSelectedGameFolder(currentInspectedFolder);
    });
  };

  document.getElementById("btnScanUnityReg").onclick = function () {
    api("/api/gallery/unity-registry").then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      var box = document.getElementById("unityRegistryList");
      box.innerHTML = "";
      var games = res.games || [];
      if (games.length === 0) {
        box.innerHTML = '<div class="empty-note">Tidak ditemukan data game Unity di Registry Windows kamu.</div>';
        return;
      }
      var grp = document.createElement("div");
      grp.className = "game-group";
      games.forEach(function (g) {
        var row = document.createElement("div");
        row.className = "save-item-row";
        row.innerHTML =
          '<div class="save-item-main">' +
            '<div class="save-item-name">' +
              '<span>' + esc(g.gameTitle) + '</span>' +
              '<span class="tag">' + esc(g.studio) + '</span>' +
              (g.unlockFlagCount > 0 ? ('<span class="tag tag-green">' + g.unlockFlagCount + ' flag galeri/unlock</span>') : '') +
            '</div>' +
            '<div class="path-text">HKCU\\' + esc(g.registrySubKey) + ' (' + g.totalKeys + ' data)</div>' +
          '</div>' +
          '<button class="btn btn-sm btn-primary">Buka Flag Unlock</button>';

        row.querySelector("button").onclick = function () {
          api("/api/gallery/unlock-registry", { registrySubKey: g.registrySubKey }).then(function (u) {
            if (!u.ok) { notify(u.error, true); return; }
            notify(u.message);
          });
        };
        grp.appendChild(row);
      });
      box.appendChild(grp);
    });
  };

  // =========================================================================
  // MENU 2: LIVE TRAINER — PILIH GAME DULU -> PANEL CHEAT BERSIH
  // =========================================================================
  function loadRunningGames() {
    var showAll = document.getElementById("chkAllProcesses").checked;
    api("/api/trainer/processes", { showAll: showAll }).then(function (res) {
      if (!res.ok) return;
      state.processes = res.processes || [];
      var grid = document.getElementById("runningGamesGrid");
      grid.innerHTML = "";

      if (state.processes.length === 0) {
        grid.innerHTML = '<div class="panel-card empty-note" style="grid-column:1/-1;">Belum ada jendela game yang terdeteksi. Buka gamenya dulu lalu klik <b>Segarkan</b>.</div>';
        return;
      }

      state.processes.forEach(function (p) {
        var blocked = p.safetyStatus === "BLOCKED_ANTICHEAT";
        var card = document.createElement("div");
        card.className = "game-pick-card";
        card.innerHTML =
          '<div style="min-width:0;flex:1;">' +
            '<div style="font-weight:700;font-size:14.5px;">' + esc(p.windowTitle || (p.name + ".exe")) + '</div>' +
            '<div class="path-text">' + esc(p.name) + '.exe &bull; PID ' + p.pid + ' &bull; ' + p.memoryMb + ' MB</div>' +
          '</div>' +
          (blocked
            ? '<span class="tag tag-muted">Anti-Cheat</span>'
            : '<button class="btn btn-sm btn-primary">Pilih Game &rarr;</button>');

        if (!blocked) {
          card.querySelector("button").onclick = function () {
            attachToGame(p);
          };
        }
        grid.appendChild(card);
      });
    });
  }

  function attachToGame(proc) {
    state.attachedProc = proc;
    document.getElementById("trainer-step-pick").classList.add("hidden");
    document.getElementById("trainer-step-studio").classList.remove("hidden");
    document.getElementById("lblAttachedGame").textContent = proc.windowTitle ? (proc.windowTitle + " (" + proc.name + ".exe)") : (proc.name + ".exe");
    document.getElementById("lblAttachedPid").textContent = "Process ID: " + proc.pid + " • RAM " + proc.memoryMb + " MB";

    // Cek apakah cocok dengan profil game (misal R.E.P.O. / AoT2)
    var matchedProf = null;
    for (var i = 0; i < state.profiles.length; i++) {
      if (state.profiles[i].id === proc.matchedProfileId) { matchedProf = state.profiles[i]; break; }
    }
    var pBar = document.getElementById("presetGuideBar");
    var pPills = document.getElementById("presetPills");
    pPills.innerHTML = "";
    if (matchedProf && matchedProf.trainerPresets && matchedProf.trainerPresets.length > 0) {
      pBar.classList.remove("hidden");
      matchedProf.trainerPresets.forEach(function (tp) {
        var b = document.createElement("button");
        b.className = "pill";
        b.textContent = "[" + tp.hotkey + "] " + tp.label;
        b.onclick = function () {
          document.getElementById("selScanType").value = tp.valueType || "int32";
          document.getElementById("inpCheatName").value = tp.label;
          document.getElementById("inpLockVal").value = tp.defaultValue;
          document.getElementById("selHotkey").value = tp.hotkey || "F1";
          notify("Template siap: " + tp.description);
        };
        pPills.appendChild(b);
      });
    } else {
      pBar.classList.add("hidden");
    }

    renderCheatCards();
  }

  document.getElementById("btnChangeGame").onclick = function () {
    state.attachedProc = null;
    document.getElementById("trainer-step-studio").classList.add("hidden");
    document.getElementById("trainer-step-pick").classList.remove("hidden");
    loadRunningGames();
  };
  document.getElementById("btnRefreshGames").onclick = loadRunningGames;
  document.getElementById("chkAllProcesses").onchange = loadRunningGames;

  document.getElementById("btnScanFirst").onclick = function () {
    if (!state.attachedProc) return;
    var val = document.getElementById("inpScanVal").value.trim();
    var vType = document.getElementById("selScanType").value;
    if (!val) { notify("Ketik dulu angka yang mau dicari.", true); return; }
    notify("Memindai memori game...");
    api("/api/trainer/scan-first", { pid: state.attachedProc.pid, valueType: vType, value: val }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      renderHits(res.hits || [], res.totalHits || 0);
    });
  };

  document.getElementById("btnScanNext").onclick = function () {
    if (!state.attachedProc) return;
    var mode = document.getElementById("selScanMode").value;
    var val = document.getElementById("inpScanVal").value.trim();
    api("/api/trainer/scan-next", { mode: mode, value: val }).then(function (res) {
      if (!res.ok) { notify(res.error, true); return; }
      renderHits(res.hits || [], res.totalHits || 0);
    });
  };

  function renderHits(hits, total) {
    document.getElementById("lblScanCount").textContent = total + " alamat ditemukan";
    var box = document.getElementById("scanHitsList");
    box.innerHTML = "";
    if (hits.length === 0) {
      box.innerHTML = '<div class="empty-note">0 hasil. Klik <b>1. Cari Pertama</b> untuk mulai ulang.</div>';
      return;
    }
    hits.forEach(function (h) {
      var row = document.createElement("div");
      row.className = "hit-item";
      row.innerHTML =
        '<div><code style="margin-right:10px;">' + esc(h.addressHex) + '</code> Nilai sekarang: <strong>' + esc(h.currentValue) + '</strong></div>' +
        '<button class="btn btn-sm btn-success">+ Kunci Jadi Cheat</button>';
      row.querySelector("button").onclick = function () {
        var name = document.getElementById("inpCheatName").value.trim() || ("Kunci Nilai (" + h.addressHex + ")");
        var lockVal = document.getElementById("inpLockVal").value.trim() || "99999";
        var hk = document.getElementById("selHotkey").value || "F1";
        api("/api/trainer/cheat-add", {
          pid: state.attachedProc.pid,
          label: name,
          address: h.addressHex,
          valueType: h.valueType,
          targetValue: lockVal,
          freeze: true,
          hotkey: hk
        }).then(function (res) {
          if (!res.ok) { notify(res.error, true); return; }
          state.activeCheats = res.activeCheats || [];
          renderCheatCards();
          notify("Cheat aktif di tombol [" + hk + "]!");
        });
      };
      box.appendChild(row);
    });
  }

  function renderCheatCards() {
    var box = document.getElementById("cheatCardsList");
    box.innerHTML = "";
    var badge = document.getElementById("navCheatCount");
    badge.classList.toggle("hidden", state.activeCheats.length === 0);
    badge.textContent = state.activeCheats.length;

    if (state.activeCheats.length === 0) {
      box.innerHTML = '<div class="empty-note">Belum ada cheat yang dikunci. Cari angkanya di panel kanan lalu klik <b>+ Kunci Jadi Cheat</b>.</div>';
      return;
    }

    state.activeCheats.forEach(function (c) {
      var item = document.createElement("div");
      item.className = "cheat-item" + (c.isFrozen ? " active" : "");
      item.innerHTML =
        '<div>' +
          '<div><kbd>' + esc(c.hotkey || "-") + '</kbd> <strong>' + esc(c.label) + '</strong></div>' +
          '<div class="path-text" style="margin-top:3px;">' + esc(c.processName) + '.exe &bull; ' + esc(c.addressHex) + '</div>' +
        '</div>' +
        '<div class="row-gap">' +
          '<input type="text" class="input" style="width:92px;text-align:right;" value="' + escAttr(c.targetValue) + '" />' +
          '<button class="btn btn-sm ' + (c.isFrozen ? "btn-success" : "btn-secondary") + '">' + (c.isFrozen ? "ON" : "OFF") + '</button>' +
          '<button class="btn btn-sm btn-secondary">&times;</button>' +
        '</div>';

      var inp = item.querySelector("input");
      var btns = item.querySelectorAll("button");
      btns[0].onclick = function () {
        api("/api/trainer/cheat-toggle", { id: c.id, targetValue: inp.value }).then(function (r) {
          if (r.ok) { state.activeCheats = r.activeCheats; renderCheatCards(); }
        });
      };
      inp.onchange = function () {
        api("/api/trainer/cheat-toggle", { id: c.id, freeze: c.isFrozen, targetValue: inp.value }).then(function (r) {
          if (r.ok) { state.activeCheats = r.activeCheats; renderCheatCards(); notify("Nilai kunci diubah ke " + inp.value); }
        });
      };
      btns[1].onclick = function () {
        api("/api/trainer/cheat-remove", { id: c.id }).then(function (r) {
          if (r.ok) { state.activeCheats = r.activeCheats; renderCheatCards(); }
        });
      };
      box.appendChild(item);
    });
  }

  // =========================================================================
  // MENU 3: BACKUP & TIME-MACHINE
  // =========================================================================
  function loadSnapshots() {
    api("/api/timemachine/list").then(function (res) {
      if (!res.ok) return;
      if (res.watchedPath && !document.getElementById("inpBackupPath").value) {
        document.getElementById("inpBackupPath").value = res.watchedPath;
      }
      var list = res.snapshots || [];
      var box = document.getElementById("snapshotsContainer");
      box.innerHTML = "";
      if (list.length === 0) {
        box.innerHTML = '<div class="empty-note">Belum ada riwayat backup. Setiap kali kamu edit save atau menekan F5, cadangannya tersimpan aman di sini.</div>';
        return;
      }
      var grp = document.createElement("div");
      grp.className = "game-group";
      list.forEach(function (s) {
        var row = document.createElement("div");
        row.className = "save-item-row";
        row.innerHTML =
          '<div class="save-item-main">' +
            '<div class="save-item-name"><span>' + esc(s.label) + '</span></div>' +
            '<div class="path-text">Asal: ' + esc(s.sourcePath) + '</div>' +
            '<div class="save-item-sub">' + esc(s.createdAt) + ' &bull; ' + fmtBytes(s.sizeBytes) + '</div>' +
          '</div>' +
          '<button class="btn btn-sm btn-primary">Kembalikan Save Ini</button>';
        row.querySelector("button").onclick = function () {
          api("/api/timemachine/restore", { id: s.id }).then(function (r) {
            if (!r.ok) { notify("Gagal restore: " + r.error, true); return; }
            notify("Berhasil dikembalikan ke: " + s.label);
          });
        };
        grp.appendChild(row);
      });
      box.appendChild(grp);
    });
  }

  document.getElementById("btnQuickRepoPath").onclick = function () {
    document.getElementById("inpBackupPath").value = "%USERPROFILE%\\AppData\\LocalLow\\semiwork\\Repo\\saves";
  };
  document.getElementById("btnQuickAotPath").onclick = function () {
    document.getElementById("inpBackupPath").value = "%USERPROFILE%\\Documents\\KoeiTecmo\\Attack on Titan2_AOT2\\SAVEDATA";
  };
  document.getElementById("btnPickBackupFolder").onclick = function () {
    api("/api/save/browse-folder").then(function (r) {
      if (r.ok && r.folderPath) document.getElementById("inpBackupPath").value = r.folderPath;
    });
  };
  document.getElementById("btnSetWatch").onclick = function () {
    var p = document.getElementById("inpBackupPath").value.trim();
    if (!p) { notify("Isi atau pilih folder save dulu.", true); return; }
    api("/api/timemachine/watch", { targetPath: p, autoWatch: false }).then(function (r) {
      if (!r.ok) { notify(r.error, true); return; }
      notify("Tombol F5 (Simpan) & F9 (Restore) aktif untuk folder tersebut!");
    });
  };
  document.getElementById("btnCreateSnap").onclick = function () {
    var p = document.getElementById("inpBackupPath").value.trim();
    if (!p) { notify("Isi atau pilih folder save dulu.", true); return; }
    api("/api/timemachine/snapshot", { targetPath: p, label: "Backup Manual" }).then(function (r) {
      if (!r.ok) { notify(r.error, true); return; }
      loadSnapshots();
      notify("Backup berhasil disimpan!");
    });
  };
  document.getElementById("btnReloadSnaps").onclick = loadSnapshots;

  document.getElementById("btnExitApp").onclick = function () {
    api("/api/app/shutdown", {}).then(function () { window.close(); });
  };

  function pollStatus() {
    api("/api/status").then(function (res) {
      if (!res.ok) return;
      state.profiles = res.profiles || [];
      state.activeCheats = res.activeCheats || [];
      renderCheatCards();
      if (res.lastHotkeyEvent && res.lastHotkeyEvent !== state.lastHotkey) {
        state.lastHotkey = res.lastHotkeyEvent;
        document.getElementById("hotkeyStatus").textContent = res.lastHotkeyEvent;
      }
    });
  }

  function esc(s) {
    return String(s == null ? "" : s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
  }
  function escAttr(s) { return esc(s).replace(/"/g, "&quot;"); }
  function fmtBytes(b) {
    if (!b || b < 1024) return (b || 0) + " B";
    if (b < 1048576) return (b / 1024).toFixed(1) + " KB";
    return (b / 1048576).toFixed(2) + " MB";
  }

  pollStatus();
  scanLocalSaves();
  setInterval(pollStatus, 2000);
})();

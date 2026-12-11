(function () {
  const SUPABASE_URL = "https://rwojdiomftillhsamjal.supabase.co";
  const SUPABASE_ANON_KEY = "sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb";

  const params = new URLSearchParams(window.location.search);
  const contentType = (params.get("type") || "live").toLowerCase();
  const contentId = params.get("id") || "";

  const elTypeLabel = document.getElementById("contentTypeLabel");
  const elLiveIndicator = document.getElementById("liveIndicator");
  const elTitle = document.getElementById("contentTitle");
  const elMeta = document.getElementById("contentMeta");
  const elMedia = document.getElementById("mediaContainer");
  const elBody = document.getElementById("contentBody");
  const elOpenApp = document.getElementById("btnOpenApp");
  const elAndroid = document.getElementById("btnAndroidStore");
  const elIos = document.getElementById("btnIosStore");

  document.getElementById("yearNow").textContent = String(new Date().getFullYear());

  const headers = {
    apikey: SUPABASE_ANON_KEY,
    Authorization: "Bearer " + SUPABASE_ANON_KEY,
  };

  async function fetchSupabase(path) {
    const res = await fetch(SUPABASE_URL + path, { headers });
    if (!res.ok) throw new Error("HTTP " + res.status);
    return res.json();
  }

  function configureDeepLink() {
    const deepLink =
      "eecctv://share?type=" +
      encodeURIComponent(contentType) +
      "&id=" +
      encodeURIComponent(contentId);

    elOpenApp.setAttribute("href", deepLink);
    elOpenApp.addEventListener("click", function () {
      window.location.href = deepLink;
    });
  }

  async function loadStoreLinks() {
    try {
      const rows = await fetchSupabase(
        "/rest/v1/app_ecosystem_config?select=android_store_url,ios_store_url&id=eq.1&limit=1"
      );
      if (Array.isArray(rows) && rows.length > 0) {
        if (rows[0].android_store_url) {
          elAndroid.setAttribute("href", rows[0].android_store_url);
        }
        if (rows[0].ios_store_url) {
          elIos.setAttribute("href", rows[0].ios_store_url);
        }
      }
    } catch (err) {
      console.warn("Impossible de charger les liens stores:", err);
    }
  }

  async function loadSharedContent() {
    try {
      if (contentType === "live") {
        elTypeLabel.textContent = "CULTE EN DIRECT";
        const rows = await fetchSupabase(
          "/rest/v1/studio_live?select=is_live,title,speaker,theme,playback_url&id=eq.1&limit=1"
        );
        const live = Array.isArray(rows) && rows[0];
        if (live) {
          elTitle.textContent = live.title || "Culte en direct EECC";
          elMeta.textContent = [live.speaker, live.theme].filter(Boolean).join(" • ");
          if (live.is_live) {
            elLiveIndicator.classList.remove("hidden");
            if (live.playback_url && !live.playback_url.includes("127.0.0.1")) {
              const video = document.createElement("video");
              video.controls = true;
              video.playsInline = true;
              video.src = live.playback_url;
              elMedia.appendChild(video);
            }
          } else {
            elBody.textContent =
              "Aucun direct n'est actif en ce moment. Ouvrez ou téléchargez EECC TV pour retrouver tous les cultes et replays.";
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "podcast" && contentId) {
        elTypeLabel.textContent = "PODCAST EECC TV";
        const rows = await fetchSupabase(
          "/rest/v1/sermons?select=title,speaker,theme,podcast_url,summary&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = [item.speaker, item.theme].filter(Boolean).join(" • ");
          if (item.podcast_url) {
            const audio = document.createElement("audio");
            audio.controls = true;
            audio.src = item.podcast_url;
            elMedia.appendChild(audio);
          }
          if (item.summary) {
            elBody.textContent = item.summary;
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "audio_summary" && contentId) {
        elTypeLabel.textContent = "CAPSULE AUDIO";
        const rows = await fetchSupabase(
          "/rest/v1/audio_summaries?select=title,speaker,description,audio_url&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = item.speaker || "EECC TV";
          if (item.audio_url) {
            const audio = document.createElement("audio");
            audio.controls = true;
            audio.src = item.audio_url;
            elMedia.appendChild(audio);
          }
          if (item.description) {
            elBody.textContent = item.description;
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "sermon_text" && contentId) {
        elTypeLabel.textContent = "RÉSUMÉ DE PRÉDICATION";
        const rows = await fetchSupabase(
          "/rest/v1/sermons?select=title,speaker,scripture_refs,summary,full_transcript&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = [item.speaker, item.scripture_refs].filter(Boolean).join(" • ");
          elBody.textContent = item.full_transcript || item.summary || "";
          elBody.classList.remove("hidden");
          return;
        }
      } else if (contentType === "short_video" && contentId) {
        elTypeLabel.textContent = "CLIP VIDÉO";
        const rows = await fetchSupabase(
          "/rest/v1/short_videos?select=title,speaker,description,video_url&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = item.speaker || "EECC TV";
          if (item.video_url) {
            const video = document.createElement("video");
            video.controls = true;
            video.playsInline = true;
            video.src = item.video_url;
            elMedia.appendChild(video);
          }
          if (item.description) {
            elBody.textContent = item.description;
            elBody.classList.remove("hidden");
          }
          return;
        }
      }

      elTitle.textContent = "Rejoignez EECC TV";
      elMeta.textContent = "Cultes en direct, Bible audio hors-ligne, Podcasts et Enseignements";
    } catch (err) {
      elTitle.textContent = "Contenu EECC TV";
      elMeta.textContent = "Téléchargez l'application EECC TV sur Android ou iOS pour y accéder.";
    }
  }

  configureDeepLink();
  loadStoreLinks();
  loadSharedContent();
})();

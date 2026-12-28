(function () {
  // Pour le serveur EECC : définir window.EECC_CONFIG = { url, key } avant ce script.
  const config = window.EECC_CONFIG || {};
  const SUPABASE_URL = config.url || "https://rwojdiomftillhsamjal.supabase.co";
  const SUPABASE_ANON_KEY = config.key || "sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb";

  const params = new URLSearchParams(window.location.search);
  const contentType = (params.get("type") || "live").toLowerCase();
  const contentId = params.get("id") || "";

  const elTypeLabel = document.getElementById("contentTypeLabel");
  const elLiveIndicator = document.getElementById("liveIndicator");
  const elTitle = document.getElementById("contentTitle");
  const elMeta = document.getElementById("contentMeta");
  const elMedia = document.getElementById("mediaContainer");
  const elHero = document.getElementById("heroFrame");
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
        elTypeLabel.textContent = "Culte";
        const rows = await fetchSupabase(
          "/rest/v1/studio_live?select=is_live,title,speaker,theme,playback_url&id=eq.1&limit=1"
        );
        const live = Array.isArray(rows) && rows[0];
        if (live) {
          elTitle.textContent = live.title || "Culte EECC";
          document.title = elTitle.textContent + " | EECC TV";
          elMeta.textContent = [live.speaker, live.theme].filter(Boolean).join(", ");
          if (live.is_live) {
            elLiveIndicator.classList.remove("hidden");
            document.body.classList.add("is-live");
            elTypeLabel.textContent = "";
            if (live.playback_url && !live.playback_url.includes("127.0.0.1")) {
              const video = document.createElement("video");
              video.controls = true;
              video.playsInline = true;
              video.src = live.playback_url;
              elMedia.appendChild(video);
              elHero.classList.add("has-media");
            }
          } else {
            elBody.textContent =
              "Le culte n'est pas en direct en ce moment. Ouvrez EECC TV pour revoir les cultes passés.";
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "podcast" && contentId) {
        elTypeLabel.textContent = "Prédication à écouter";
        const rows = await fetchSupabase(
          "/rest/v1/sermons?select=title,speaker,theme,podcast_url,summary&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = [item.speaker, item.theme].filter(Boolean).join(", ");
          if (item.podcast_url) {
            const audio = document.createElement("audio");
            audio.controls = true;
            audio.src = item.podcast_url;
            elMedia.appendChild(audio);
              elHero.classList.add("has-media");
          }
          if (item.summary) {
            elBody.textContent = item.summary;
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "audio_summary" && contentId) {
        elTypeLabel.textContent = "Capsule audio";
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
              elHero.classList.add("has-media");
          }
          if (item.description) {
            elBody.textContent = item.description;
            elBody.classList.remove("hidden");
          }
          return;
        }
      } else if (contentType === "sermon_text" && contentId) {
        elTypeLabel.textContent = "Texte de prédication";
        const rows = await fetchSupabase(
          "/rest/v1/sermons?select=title,speaker,scripture_refs,summary,full_transcript&id=eq." +
            encodeURIComponent(contentId) +
            "&limit=1"
        );
        const item = Array.isArray(rows) && rows[0];
        if (item) {
          elTitle.textContent = item.title;
          elMeta.textContent = [item.speaker, item.scripture_refs].filter(Boolean).join(", ");
          elBody.textContent = item.full_transcript || item.summary || "";
          elBody.classList.remove("hidden");
          return;
        }
      } else if (contentType === "short_video" && contentId) {
        elTypeLabel.textContent = "Clip vidéo";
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
              elHero.classList.add("has-media");
          }
          if (item.description) {
            elBody.textContent = item.description;
            elBody.classList.remove("hidden");
          }
          return;
        }
      }

      elTitle.textContent = "Ce contenu n'est plus disponible";
      elMeta.textContent = "Retrouvez les cultes en direct, la Bible et les prédications dans EECC TV.";
    } catch (err) {
      elTitle.textContent = "Le contenu ne se charge pas";
      elMeta.textContent = "Vérifiez votre connexion, ou ouvrez-le directement dans EECC TV.";
    }
  }

  configureDeepLink();
  loadStoreLinks();
  loadSharedContent();
})();

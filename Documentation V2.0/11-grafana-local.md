# Grafana local și MCP

Grafana OSS `13.4.0` rulează la [http://127.0.0.1:3000/](http://127.0.0.1:3000/). Serverul oficial `mcp-grafana` `2.7.0` rulează separat la `http://127.0.0.1:8000/mcp` (Streamable HTTP). Ambele porturi sunt publicate numai pe loopback. Conturile, tokenurile și dashboardurile Grafana rămân în volumul Podman `prism-grafana-local-data` la oprire. Grafana, serverul MCP și Loki pentru Monitoring fac parte din [pornirea standard a demo-ului Prism](08-demo-local.md).

## Pornire și autentificare

Din rădăcina repo-ului, cu mașina Podman rootless pornită:

```powershell
powershell.exe -NoProfile -File .\infra\grafana-local.ps1 -Action Start
powershell.exe -NoProfile -File .\infra\grafana-local.ps1 -Action CopyInitialPassword
```

Autentifică-te în Grafana ca `admin`, cu parola inițială copiată în clipboard, apoi setează o parolă nouă în Grafana. Comanda de copiere nu afișează parola și este utilă doar înainte de schimbarea ei. Pentru starea containerelor folosește `-Action Status`; pentru oprire, `-Action Stop`.

## Conectare în Prism

1. În Grafana, mergi la **Administration → Users and access → Service accounts → Add service account**. Creează un cont cu rol **Viewer**.
2. În contul creat, alege **Add service account token** și setează o expirare. Copiază tokenul afișat de Grafana.
3. Ca Manager, deschide [Connectivity → Grafana MCP](https://localhost:5081/settings/mcp?provider=grafana). Alege **Set up Grafana token → Verify and save token**. Prism verifică `search_dashboards` prin MCP și stochează tokenul cu Windows DPAPI. Un răspuns valid cu zero dashboarduri este o conectare reușită.

**Check Grafana MCP** reface proba inclusiv după restart. **Disconnect** elimină tokenul din Prism; revocarea lui se face în Grafana. Într-un alt client MCP, configurează `http://127.0.0.1:8000/mcp` cu transport Streamable HTTP și antetul `X-Grafana-Service-Account-Token`, furnizat din stocarea de secrete a clientului.

Conexiunea de bază este pentru citirea dashboardurilor. Endpointurile Prism pentru credențiale sunt sub `/api/v1/mcp/grafana`, numai pentru Manager.

**Verificat live:** health pentru Grafana și MCP, autentificarea administratorului inițial și căutarea prin MCP cu token Viewer temporar. În Chrome, pe o instanță Prism izolată, formularul a respins tokenul invalid și a confirmat verificarea, salvarea protejată, reverificarea și deconectarea. Un cont Developer a primit `403` la status. Contul Grafana de test a fost eliminat după probă.

## Demo Monitoring · DishRating

Pornește stiva pentru ID-ul proiectului de preview și setează `Monitoring__ProjectId` la același GUID ca `AppPreview__ProjectId` în procesul Prism (sau `Monitoring:ProjectId` în configurația locală). Scriptul pornește Loki, adaugă sursa și dashboardul local, și limitează interogările Loki MCP la proiectul ales. Continuă să folosească tokenul salvat în Prism.

```powershell
powershell.exe -NoProfile -File .\infra\grafana-local.ps1 -Action Start -MonitoringProjectId c4aa5afa-b8b2-417d-920b-c3d7179c0c72
```

În **App preview**, folosește **Restart from main** pentru aplicarea demonstrației la buildul local. În preview apasă **Trigger demo error**. Vei vedea răspunsul `HTTP 500` și ID-ul evenimentului; restul aplicației rămâne disponibil. În **Monitoring**, deschide dashboardul proiectului sau verifică ultimele erori. **Ask Prism → Verifică erorile Grafana** adaugă în chat rezultatele citite prin MCP și un link **Interogare Grafana Explore** cu LogQL și intervalul exact folosit. Nu este necesar IBM. La prima deschidere a chatului, creează o sesiune dacă nu există.

Doar evenimentele sintetice cu identificator valid sunt colectate din logul preview-ului de proiect. Prism trimite către Loki un mesaj fix, un ID și ora; logurile brute și stack trace-urile nu sunt colectate. Citirea vede cel mult 10 evenimente din ultimele 30 de minute; autentificarea în Grafana este separată pentru dashboard și Explore. Demo-ul nu face modificări în repo-ul GitHub DishRating.

**Verificat live:** în Chrome, butonul a returnat `HTTP 500`, iar același ID a apărut în **Monitoring** și în conversația **Ask Prism** pe o instanță Prism cu PostgreSQL izolat. Linkul Explore păstrează interogarea LogQL și intervalul absolut de 30 de minute. Endpointul de sănătate DishRating a rămas disponibil. Înainte de declanșare, aceeași interogare a returnat o listă goală.

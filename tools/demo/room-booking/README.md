# RoomBooking — al doilea proiect demo Prism

Aplicație mică Node.js, independentă de DishRating și de runner. Rulează `node --test` în acest director. `node server.mjs` pornește un API pe `127.0.0.1:5310`, cu rezervări în memorie. `POST /reservations` acceptă `room`, `start` și `end` (UTC ISO 8601, de exemplu `2027-01-12T09:00:00Z`). Întoarce `201`, `400` pentru o cerere invalidă sau `409` pentru o suprapunere în aceeași sală. Intervalele sunt de forma `[start, end)`; o rezervare poate începe când alta se termină.

Pentru repetiția cu GitHub, copiază acest starter într-un repo de test autorizat cu branch implicit `trunk`. Fișierul `.github/workflows/booking.yml` trebuie să fie în rădăcina acelui repo. Workflow-ul rulează la push în repo-ul demo, astfel încât check-ul să aparțină commitului de pe branch-ul PR-ului. În Prism creează un proiect separat, configurează repo-ul și `trunk`, atribuie doi Developeri și asociază un PR dintr-un branch al aceluiași repo. Mapează criteriul de suprapunere la check-ul **Reservation policy** după ce acesta a fost observat. Vezi [repetiția cu trei conturi](../../../docs/verificare.md#repetiția-cu-trei-conturi).

Acesta este un exemplu local, nu un serviciu de rezervări pentru producție. Nu are persistență sau autentificare. Repo-ul GitHub de test și executarea workflow-ului live sunt pași separați.

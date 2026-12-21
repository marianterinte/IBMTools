# Prism — conturi demo locale

Deschide [Sign in to Prism](https://localhost:5081/). Pentru proiectul demonstrativ **DishRating** din baza Neon configurată:

| Rol | Email | Parolă demo |
|---|---|---|
| Manager | `manager@prism.demo` | `manager` |
| Developer (contul inițial) | `developer@prism.demo` | `developer` |
| Developer 1 | `developer1@prism.demo` | `developer` |
| Developer 2 | `developer2@prism.demo` | `developer` |

Tastează parola direct. Parolele sunt intenționat simple pentru demo și nu cer fișiere cu credențiale sau clipboard. PostgreSQL stochează hashurile, nu parolele în clar. Folosește **Profile → Sign out** sau profiluri separate de browser ca să schimbi contul.

Aceste conturi funcționează de pe orice stație Prism conectată la aceeași bază Neon. Pe altă bază dedicată demo-ului, aplică schema și rulează o singură dată [seed-ul cu parole simple](09-demo-echipa.md#parole-simple-doar-pentru-dishrating-demo). Nu folosi parolele demo pe instanțe de producție sau pe baze care conțin proiecte reale.

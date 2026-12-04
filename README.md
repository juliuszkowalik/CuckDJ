# CuckDJ

CuckDJ to lokalna aplikacja desktopowa w Avalonia i .NET do układania setów DJ-skich z eksportu XML rekordboxa. Wersja `0.1.0` jest wersją rozwojową. Projekt stosuje format `MAJOR.MINOR.PATCH`, a wersje przed wydaniem produkcyjnym zaczynają się od `0`.

## Uruchomienie

Zainstaluj .NET SDK 10 lub nowszy i uruchom polecenia w katalogu repozytorium.

```sh
dotnet build CuckDJ.slnx
dotnet run --project CuckDJ
```

W Riderze otwórz `CuckDJ.slnx` i uruchom projekt `CuckDJ` jako aplikację .NET.

## Układanie seta

1. Wyeksportuj bibliotekę rekordboxa jako XML. W aplikacji kliknij **Otwórz XML** i zaznacz playlisty, których chcesz użyć.
2. Ustaw nazwę projektu, docelowy czas i limit różnicy BPM. Użyj klawisza Enter lub przejdź do innego pola, aby zapisać ustawienia. **Nowy set** tworzy pustą setlistę z playlistami i ustawieniami aktywnego projektu.
3. Dodaj pierwszy utwór z biblioteki przyciskiem **+** lub przeciągnij go za uchwyt. Kolejne utwory możesz wybierać z biblioteki albo z listy propozycji. Użyj strzałek lub przeciągnij uchwyt utworu, aby zmienić kolejność. Możesz także podmienić utwór, usunąć go lub ustawić jego energię w skali 1–10.
4. Kliknij **Eksport M3U8**, aby zapisać setlistę w UTF-8 w kolejności widocznej w aplikacji. Jeśli plik muzyczny jest niedostępny, eksport zachowuje jego znaną ścieżkę i pokazuje ostrzeżenie. Utwory bez ścieżki są pomijane z ostrzeżeniem.

Propozycje uwzględniają tempo z korektą half-time i double-time, zgodność tonacji Camelota, gatunek oraz dopasowanie do krzywej energii. W szczegółach wyniku można sprawdzić, skąd wzięła się punktacja.

## Dane lokalne

Sety, playlisty, energia i ustawienia zapisują się w bazie SQLite w katalogu danych lokalnych użytkownika, w pliku `CuckDJ/vibesetlist.sqlite3`. Na Windows jest to `%LOCALAPPDATA%\CuckDJ\vibesetlist.sqlite3`. Jeśli pod nową ścieżką nie ma bazy, CuckDJ otwiera istniejącą bazę Avalonia z katalogu `VibeSetlistCreator`.

Baza zachowuje schemat poprzedniej wersji. Aby przenieść dotychczasowe projekty na Windows, zamknij obie aplikacje, zrób kopię zapasową i skopiuj plik `vibesetlist.sqlite3` z katalogu `LocalState` starego pakietu UWP do nowego katalogu danych. Wykonaj to przed dodaniem projektów w wersji Avalonia, ponieważ plik bazy zawiera wszystkie projekty.

Eksport korzysta ze ścieżek do plików muzycznych zapisanych w XML. Po przeniesieniu muzyki na inny komputer mogą wymagać aktualizacji w rekordboxie i ponownego eksportu XML.

## Cele wersji 0.x

- Utrzymać prosty lokalny przepływ od importu XML przez układanie seta do eksportu M3U8.
- Używać jednej aplikacji Avalonia na desktopie. Najpierw dopracować przepływ na Windows, a potem zweryfikować uruchamianie, selektory plików i ścieżki muzyczne na macOS i Linuksie.
- Sprawdzić eksport na przykładowych bibliotekach rekordboxa i przygotować łatwe do uruchomienia paczki po potwierdzeniu podstawowego przepływu.

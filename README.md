# CuckDJ

CuckDJ 1.2.1 to lokalna aplikacja desktopowa w Avalonia i .NET do układania setów DJ-skich z eksportu XML lub biblioteki USB rekordboxa i zapisywania ich jako playlisty M3U8.

## Uruchomienie

Zainstaluj .NET SDK 10 lub nowszy i uruchom polecenia w katalogu repozytorium.

```sh
dotnet build CuckDJ.slnx
dotnet run --project CuckDJ
```

W Riderze otwórz `CuckDJ.slnx` i uruchom projekt `CuckDJ` jako aplikację .NET.

## Układanie seta

1. Użyj **Import USB**, aby wybrać dysk USB lub folder ze skopiowanym eksportem rekordboxa. Możesz też wyeksportować bibliotekę jako XML i użyć **Import XML**. W menu **⋯** obok listy setów wybierz **New set**, aby utworzyć pustą setlistę. W sekcji **Playlists** wybierz playlisty dla danego seta lub użyj **Select all** w menu tej sekcji, aby przeglądać całą bibliotekę.
2. W menu **⋯** obok listy setów wybierz **Rename set**, aby zmienić nazwę, albo **Delete set**, aby usunąć zapisany projekt po potwierdzeniu. W sekcji **Scoring** ustaw **Tempo direction**. Domyślna opcja **Growing** premiuje wzrost tempa. Wybór zapisuje się dla danego seta. Biblioteka pozostaje dostępna również po usunięciu ostatniego seta.
3. Dodaj pierwszy utwór przyciskiem **+** lub przeciągnij go za uchwyt. Od tego momentu bibliotekę zastępuje panel **Track Suggestions**. Wybierz koniec seta, miejsce obok zaznaczonego utworu lub jego podmianę. Kolejność zmienisz, przeciągając uchwyt lub używając **Alt+↑** i **Alt+↓**. Na Windows **Spacja** odtwarza, wstrzymuje lub wznawia utwór z aktywnego zaznaczenia. Przyciskami **‹** i **›** pod paskiem odsłuchu przejdziesz do sąsiednich utworów na tej samej liście. W **Audio** wybierzesz wyjście WASAPI lub ASIO. Użyj **Undo** lub **Ctrl+Z**, aby cofnąć ostatnią edycję seta w bieżącej sesji. **Clear Set** opróżnia setlistę po potwierdzeniu.
4. Kliknij **Export M3U8**, aby zapisać setlistę w UTF-8 w kolejności widocznej w aplikacji. Przed zapisem aplikacja wyświetli ewentualne problemy ze ścieżkami. W menu **⋯** przy utworze z brakującym plikiem użyj **Relink audio**, aby wskazać plik lub folder zastępczy. Jeśli wybierzesz eksport mimo ostrzeżenia, M3U8 zachowa znane ścieżki do niedostępnych plików i pominie pozycje bez poprawnej ścieżki.

Po najechaniu kursorem na propozycję widać wynik i punkty za tempo, Camelot i gatunek. Najwięcej punktów za tempo daje to samo BPM co w utworze pokazanym nad listą propozycji. Wśród zbliżonych zmian **Growing** premiuje wyższe BPM, a **Decreasing** niższe. Odległość tempa uwzględnia half-time i double-time. Przy wstawianiu lub podmianie w środku seta aplikacja sprawdza tonację, gatunek i wykonawcę po obu stronach. Suma czasu utworów nie uwzględnia nakładania się ich w miksie.

Import USB czyta rekordbox Device Library z pliku `PIONEER/rekordbox/export.pdb`, zachowuje foldery playlist i dodaje siatki rytmiczne z plików analizy, jeśli są dostępne. Do odsłuchu używa plików audio z USB lub z kopii eksportu, więc zachowaj strukturę folderów. Jeśli na dysku jest tylko OneLibrary (`exportLibrary.db`), najpierw zsynchronizuj biblioteki w rekordboxie. [Instrukcja synchronizacji rekordboxa](https://rekordbox.com/en/support/faq/onelibrary-7/)

Propozycje obejmują wszystkie utwory z wybranych playlist, których jeszcze nie ma w secie. Wyszukiwarka zawęża tę listę. Niedopasowanie tempa lub tonacji obniża punktację, a wspólny wykonawca odejmuje 10 punktów za przejście. Przy dwóch sąsiadach kara jest uśredniana.

W sekcji **Scoring** ustawisz wagi dla danego seta. Domyślne wartości to 32 za tempo, 32 za Camelot i 8 za gatunek. Kliknij **Apply**, aby zapisać wagi i przeliczyć propozycje, lub **Reset**, aby przywrócić domyślne wagi. Waga 0 wyłącza punktację dla danego kryterium.

Na Windows możesz odsłuchać przejście. Włącz odsłuch pierwszego utworu, zaznacz drugi i kliknij **Mix selected**. Przyciski **−20 ms** i **+20 ms** przesuwają drugi utwór, a suwak ustawia proporcje głośności. **End mix** wraca do odsłuchu pierwszego utworu.

Synchronizacja dopasowuje tempo przez zmianę prędkości i wysokości dźwięku drugiego utworu. Jest dostępna przy zmianie prędkości do 25%. Po ponownym imporcie XML zawierającego siatki rytmiczne aplikacja używa pierwszego znacznika każdego utworu do wyrównania uderzeń. Przy zmiennym tempie lub bez siatek użyj przycisków przesunięcia, aby skorygować rozjazd.

## Dane lokalne

Wspólna biblioteka, sety i ustawienia zapisują się w bazie SQLite w katalogu danych lokalnych użytkownika, w pliku `CuckDJ/vibesetlist.sqlite3`. Na Windows jest to `%LOCALAPPDATA%\CuckDJ\vibesetlist.sqlite3`. Jeśli pod nową ścieżką nie ma bazy, CuckDJ otwiera istniejącą bazę Avalonia z katalogu `VibeSetlistCreator`.

Baza obsługuje dane poprzedniej wersji. Aby przenieść dotychczasowe projekty na Windows, zamknij obie aplikacje, zrób kopię zapasową i skopiuj plik `vibesetlist.sqlite3` z katalogu `LocalState` starego pakietu UWP do nowego katalogu danych. Wykonaj to przed dodaniem projektów w wersji Avalonia, ponieważ plik bazy zawiera wszystkie projekty.

Przy pierwszym uruchomieniu aplikacja scala dawne kopie biblioteki ze wszystkich zapisanych setów i zachowuje kolejność utworów w setlistach. **Import USB** i **Import XML** odświeżają tę samą wspólną bibliotekę. Utwory użyte w zapisanych setach pozostają w tych setach także wtedy, gdy brakuje ich w nowym eksporcie.

Eksport korzysta ze ścieżek zapisanych w XML lub poprawionych przez **Relink audio**.

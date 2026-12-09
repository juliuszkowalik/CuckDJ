# CuckDJ

CuckDJ 1.2.0 to lokalna aplikacja desktopowa w Avalonia i .NET do układania setów DJ-skich z eksportu XML rekordboxa i zapisywania ich jako playlisty M3U8.

## Uruchomienie

Zainstaluj .NET SDK 10 lub nowszy i uruchom polecenia w katalogu repozytorium.

```sh
dotnet build CuckDJ.slnx
dotnet run --project CuckDJ
```

W Riderze otwórz `CuckDJ.slnx` i uruchom projekt `CuckDJ` jako aplikację .NET.

## Układanie seta

1. Wyeksportuj bibliotekę rekordboxa jako XML i użyj **Import XML**, aby wczytać wspólną kolekcję. W menu **⋯** obok listy setów wybierz **New set**, aby utworzyć pustą setlistę. W sekcji **Playlists** wybierz playlisty dla danego seta lub użyj **Select all** w menu tej sekcji, aby przeglądać całą bibliotekę.
2. W menu **⋯** obok listy setów wybierz **Rename set**, aby zmienić nazwę, albo **Delete set**, aby usunąć zapisany projekt po potwierdzeniu. W polach **BPM range** pod listą setów ustaw minimalną i maksymalną zmianę BPM. Naciśnij Enter lub przejdź do innego pola, aby zapisać ustawienia. Biblioteka pozostaje dostępna również po usunięciu ostatniego seta.
3. Dodaj pierwszy utwór przyciskiem **+** lub przeciągnij go za uchwyt. Od tego momentu bibliotekę zastępuje panel **Track Suggestions**. Wybierz koniec seta, miejsce obok zaznaczonego utworu lub jego podmianę. Kolejność zmienisz, przeciągając uchwyt lub używając **Alt+↑** i **Alt+↓**. Na Windows **Spacja** odtwarza, wstrzymuje lub wznawia utwór z aktywnego zaznaczenia. Przyciskami **‹** i **›** pod paskiem odsłuchu przejdziesz do sąsiednich utworów na tej samej liście. W **Audio** wybierzesz wyjście WASAPI lub ASIO. Użyj **Undo** lub **Ctrl+Z**, aby cofnąć ostatnią edycję seta w bieżącej sesji. **Clear Set** opróżnia setlistę po potwierdzeniu.
4. Kliknij **Export M3U8**, aby zapisać setlistę w UTF-8 w kolejności widocznej w aplikacji. Przed zapisem aplikacja wyświetli ewentualne problemy ze ścieżkami. W menu **⋯** przy utworze z brakującym plikiem użyj **Relink audio**, aby wskazać plik lub folder zastępczy. Jeśli wybierzesz eksport mimo ostrzeżenia, M3U8 zachowa znane ścieżki do niedostępnych plików i pominie pozycje bez poprawnej ścieżki.

Po najechaniu kursorem na propozycję widać wynik i punkty za tempo, Camelot i gatunek. Wynik za tempo premiuje środek zakresu zmiany BPM. Zakres od −6 do +10 premiuje wzrost o +2 BPM. Tempo uwzględnia half-time i double-time, a porównanie tonacji korzysta z kodów Camelota. Przy wstawianiu lub podmianie w środku seta aplikacja sprawdza oba sąsiednie przejścia. Suma czasu utworów nie uwzględnia nakładania się ich w miksie.

W sekcji **Algorithm Weights** ustawisz wagi dla danego seta. Domyślne wartości to 24 za tempo, 40 za Camelot i 8 za gatunek. Kliknij **Apply**, aby zapisać ustawienia i przeliczyć propozycje, lub **Reset**, aby przywrócić wartości domyślne. Waga 0 wyłącza punktację dla danego kryterium, a filtry przejść nadal obowiązują.

Na Windows możesz odsłuchać przejście. Włącz odsłuch pierwszego utworu, zaznacz drugi i kliknij **Mix selected**. Przyciski **−20 ms** i **+20 ms** przesuwają drugi utwór, a suwak ustawia proporcje głośności. **End mix** wraca do odsłuchu pierwszego utworu.

Synchronizacja dopasowuje tempo przez zmianę prędkości i wysokości dźwięku drugiego utworu. Jest dostępna przy zmianie prędkości do 25%. Po ponownym imporcie XML zawierającego siatki rytmiczne aplikacja używa pierwszego znacznika każdego utworu do wyrównania uderzeń. Przy zmiennym tempie lub bez siatek użyj przycisków przesunięcia, aby skorygować rozjazd.

## Dane lokalne

Wspólna biblioteka, sety i ustawienia zapisują się w bazie SQLite w katalogu danych lokalnych użytkownika, w pliku `CuckDJ/vibesetlist.sqlite3`. Na Windows jest to `%LOCALAPPDATA%\CuckDJ\vibesetlist.sqlite3`. Jeśli pod nową ścieżką nie ma bazy, CuckDJ otwiera istniejącą bazę Avalonia z katalogu `VibeSetlistCreator`.

Baza obsługuje dane poprzedniej wersji. Aby przenieść dotychczasowe projekty na Windows, zamknij obie aplikacje, zrób kopię zapasową i skopiuj plik `vibesetlist.sqlite3` z katalogu `LocalState` starego pakietu UWP do nowego katalogu danych. Wykonaj to przed dodaniem projektów w wersji Avalonia, ponieważ plik bazy zawiera wszystkie projekty.

Przy pierwszym uruchomieniu aplikacja scala dawne kopie biblioteki ze wszystkich zapisanych setów i zachowuje kolejność utworów w setlistach. Ponowny **Import XML** odświeża wspólną bibliotekę. Utwory użyte w zapisanych setach pozostają w tych setach także wtedy, gdy brakuje ich w nowym eksporcie.

Eksport korzysta ze ścieżek zapisanych w XML lub poprawionych przez **Relink audio**.

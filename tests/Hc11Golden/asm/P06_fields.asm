* P06 field separators and comments
	ORG	$C000
        LDAA    #1          spaces only
	LDAA	#2	tab separated comment
	LDAA	#3 ; semicolon comment
	LDAA	#4 * star comment
	LDAA	#5
	NOP	comment after inherent
	NOP
;	full line semicolon comment
* full line star comment

	   
LBL	LDAA	#6	labeled
	STOP
	END
